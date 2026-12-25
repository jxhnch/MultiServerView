#!/usr/bin/env bash
# Local SSH server for the integration tests. Only for throwaway machines: it creates a user with a known password.
set -euo pipefail
dir=${1:?folder for the test keys}
owner=${2:?user who runs the tests}

command -v sshd >/dev/null || [ -x /usr/sbin/sshd ] || { apt-get update -qq; apt-get install -y -qq openssh-server; }
id msvtest >/dev/null 2>&1 || useradd -m -s /bin/bash msvtest
echo 'msvtest:testpw-123' | chpasswd

mkdir -p "$dir" /run/sshd
[ -f "$dir/hostkey" ] || ssh-keygen -q -t ed25519 -N '' -f "$dir/hostkey"
[ -f "$dir/userkey" ] || ssh-keygen -q -t ed25519 -N '' -f "$dir/userkey"
[ -f "$dir/userkey_pp" ] || ssh-keygen -q -t rsa -b 3072 -N 'pp-secret' -f "$dir/userkey_pp"
install -d -m 700 -o msvtest -g msvtest /home/msvtest/.ssh
cat "$dir/userkey.pub" "$dir/userkey_pp.pub" > /home/msvtest/.ssh/authorized_keys
chown msvtest:msvtest /home/msvtest/.ssh/authorized_keys
chmod 600 /home/msvtest/.ssh/authorized_keys
chown "$owner" "$dir" "$dir"/userkey*

cat > "$dir/cfg" <<CFG
Port 2222
ListenAddress 127.0.0.1
HostKey $dir/hostkey
PidFile $dir/pid
UsePAM no
PasswordAuthentication yes
KbdInteractiveAuthentication no
AllowTcpForwarding yes
MaxStartups 100
Subsystem sftp internal-sftp
CFG
/usr/sbin/sshd -f "$dir/cfg" -E "$dir/log"
