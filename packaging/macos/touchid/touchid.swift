import CryptoKit
import Darwin
import Foundation
import LocalAuthentication
import Security

private let ok: Int32 = 0
private let failed: Int32 = 1
private let cancelled: Int32 = 2
private let lockedOut: Int32 = 3

private func code(_ error: Error) -> Int32 {
    var current: NSError? = error as NSError
    while let e = current {
        if e.domain == LAError.errorDomain {
            switch LAError.Code(rawValue: e.code) {
            case .userCancel, .systemCancel, .appCancel, .userFallback: return cancelled
            case .biometryLockout: return lockedOut
            default: return failed
            }
        }
        current = e.userInfo[NSUnderlyingErrorKey] as? NSError
    }
    return failed
}

@_cdecl("msv_touchid_available")
public func available() -> Int32 {
    guard SecureEnclave.isAvailable else { return 0 }
    return LAContext().canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: nil) ? 1 : 0
}

// biometric = 0 is only for the self-test on machines without a fingerprint
@_cdecl("msv_touchid_create")
public func create(_ biometric: Int32, _ handle: UnsafeMutablePointer<UInt8>, _ capacity: Int32,
                   _ length: UnsafeMutablePointer<Int32>, _ publicKey: UnsafeMutablePointer<UInt8>) -> Int32 {
    let flags: SecAccessControlCreateFlags = biometric == 0 ? .privateKeyUsage : [.privateKeyUsage, .biometryCurrentSet]
    guard let access = SecAccessControlCreateWithFlags(nil, kSecAttrAccessibleWhenUnlockedThisDeviceOnly, flags, nil) else { return failed }
    do {
        let key = try SecureEnclave.P256.KeyAgreement.PrivateKey(accessControl: access)
        let data = key.dataRepresentation
        guard data.count <= Int(capacity) else { return failed }
        data.copyBytes(to: handle, count: data.count)
        length.pointee = Int32(data.count)
        let point = key.publicKey.x963Representation
        point.copyBytes(to: publicKey, count: point.count)
        return ok
    } catch {
        return code(error)
    }
}

@_cdecl("msv_touchid_agree")
public func agree(_ handle: UnsafePointer<UInt8>, _ length: Int32, _ peer: UnsafePointer<UInt8>, _ secret: UnsafeMutablePointer<UInt8>) -> Int32 {
    let context = LAContext()
    context.localizedReason = "unlock your vault"
    context.localizedFallbackTitle = ""
    do {
        let key = try SecureEnclave.P256.KeyAgreement.PrivateKey(
            dataRepresentation: Data(bytes: handle, count: Int(length)), authenticationContext: context)
        let other = try P256.KeyAgreement.PublicKey(x963Representation: Data(bytes: peer, count: 65))
        let shared = try key.sharedSecretFromKeyAgreement(with: other)
        shared.withUnsafeBytes { bytes in
            for i in 0..<32 { secret[i] = bytes[i] }
        }
        return ok
    } catch {
        return code(error)
    }
}

// Shared memory of the kernel: it outlives the program but not a restart, and only this user can open it.
@_cdecl("msv_session_write")
public func sessionWrite(_ name: UnsafePointer<CChar>, _ data: UnsafePointer<UInt8>, _ length: Int32) -> Int32 {
    shm_unlink(name)
    let file = msv_shm_open(name, O_CREAT | O_EXCL | O_RDWR, 0o600)
    guard file >= 0 else { return failed }
    defer { close(file) }
    let size = Int(length)
    guard ftruncate(file, off_t(size)) == 0,
          let memory = mmap(nil, size, PROT_READ | PROT_WRITE, MAP_SHARED, file, 0), memory != MAP_FAILED else {
        shm_unlink(name)
        return failed
    }
    memcpy(memory, data, size)
    munmap(memory, size)
    return ok
}

@_cdecl("msv_session_read")
public func sessionRead(_ name: UnsafePointer<CChar>, _ data: UnsafeMutablePointer<UInt8>, _ length: Int32) -> Int32 {
    let file = msv_shm_open(name, O_RDONLY, 0)
    guard file >= 0 else { return failed }
    defer { close(file) }
    let size = Int(length)
    var info = stat()
    guard fstat(file, &info) == 0, info.st_uid == getuid(), info.st_size >= size,
          let memory = mmap(nil, size, PROT_READ, MAP_SHARED, file, 0), memory != MAP_FAILED else { return failed }
    memcpy(data, memory, size)
    munmap(memory, size)
    return ok
}

@_cdecl("msv_session_clear")
public func sessionClear(_ name: UnsafePointer<CChar>) {
    shm_unlink(name)
}
