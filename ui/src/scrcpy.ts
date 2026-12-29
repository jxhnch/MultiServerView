/**
 * Client part of scrcpy 5.2 (https://github.com/Genymobile/scrcpy): reads the video stream and writes the control messages.
 * The formats are those of Streamer.java and ControlMessageReader.java. They change with every version of the server that is
 * embedded in the host (src/MultiServerView.Core/Android/scrcpy).
 */

const FLAG_SESSION = 0x80000000;
const FLAG_CONFIG = 0x40000000;
const FLAG_KEY_FRAME = 0x20000000;
const CODEC_H264 = 0x68323634;

export type VideoPacket =
  /** A new picture size (start, rotation). */
  | { type: 'size'; width: number; height: number }
  /** H.264 parameter sets, needed in front of the next key frame. */
  | { type: 'config'; data: Uint8Array }
  | { type: 'frame'; data: Uint8Array; key: boolean; timestamp: number };

/** Cuts the bytes of the video socket into packets; the pieces can arrive in any size. */
export class VideoParser {
  private chunks: Uint8Array[] = [];
  private available = 0;
  private codecRead = false;
  private header: { config: boolean; key: boolean; timestamp: number; size: number } | null = null;

  push(chunk: Uint8Array): VideoPacket[] {
    this.chunks.push(chunk);
    this.available += chunk.length;
    const packets: VideoPacket[] = [];
    if (!this.codecRead) {
      const b = this.take(4);
      if (!b) return packets;
      const codec = view(b).getUint32(0);
      if (codec !== CODEC_H264) throw new Error('The device could not start the video.');
      this.codecRead = true;
    }
    for (;;) {
      if (!this.header) {
        const b = this.take(12);
        if (!b) return packets;
        const v = view(b);
        const high = v.getUint32(0);
        if (high >= FLAG_SESSION) {
          packets.push({ type: 'size', width: v.getUint32(4), height: v.getUint32(8) });
          continue;
        }
        this.header = { config: (high & FLAG_CONFIG) !== 0, key: (high & FLAG_KEY_FRAME) !== 0, timestamp: (high & 0x1fffffff) * 2 ** 32 + v.getUint32(4), size: v.getUint32(8) };
      }
      const data = this.take(this.header.size);
      if (!data) return packets;
      const { config, key, timestamp } = this.header;
      this.header = null;
      packets.push(config ? { type: 'config', data } : { type: 'frame', data, key, timestamp });
    }
  }

  private take(length: number): Uint8Array | null {
    if (this.available < length) return null;
    const out = new Uint8Array(length);
    let at = 0;
    while (at < length) {
      const first = this.chunks[0];
      const n = Math.min(first.length, length - at);
      out.set(first.subarray(0, n), at);
      at += n;
      if (n === first.length) this.chunks.shift();
      else this.chunks[0] = first.subarray(n);
    }
    this.available -= length;
    return out;
  }
}

const view = (b: Uint8Array) => new DataView(b.buffer, b.byteOffset, b.byteLength);

/** "avc1.640028": profile, constraints and level are the first bytes of the sequence parameter set (NAL type 7). */
export function h264Codec(config: Uint8Array): string {
  for (let i = 0; i + 6 < config.length; i++)
    if (config[i] === 0 && config[i + 1] === 0 && config[i + 2] === 1 && (config[i + 3] & 0x1f) === 7)
      return 'avc1.' + [...config.subarray(i + 4, i + 7)].map((x) => x.toString(16).padStart(2, '0')).join('');
  throw new Error('The device sent an unknown video format.');
}

/** Decodes the packets and draws every frame on the canvas, whose size becomes the size of the video. */
export class VideoDrawer {
  private decoder: VideoDecoder | null = null;
  private size = { width: 0, height: 0 };
  private config: Uint8Array | null = null;
  private closed = false;

  constructor(
    private readonly canvas: HTMLCanvasElement,
    private readonly onFrame: () => void,
    private readonly onError: (e: Error) => void,
  ) {}

  push(packet: VideoPacket): void {
    if (this.closed) return;
    if (packet.type === 'size') {
      this.size = { width: packet.width, height: packet.height };
    } else if (packet.type === 'config') {
      this.config = packet.data;
      this.restart(h264Codec(packet.data));
    } else {
      let data = packet.data;
      if (this.config) {
        if (!packet.key) return; // nothing can be shown before the first key frame
        data = new Uint8Array(this.config.length + packet.data.length);
        data.set(this.config);
        data.set(packet.data, this.config.length);
        this.config = null;
      }
      this.decoder?.decode(new EncodedVideoChunk({ type: packet.key ? 'key' : 'delta', timestamp: packet.timestamp, data }));
    }
  }

  private restart(codec: string) {
    this.stop();
    const { width, height } = this.size;
    const context = this.canvas.getContext('2d', { alpha: false })!;
    const decoder = new VideoDecoder({
      output: (frame) => {
        try {
          if (this.decoder !== decoder) return;
          if (this.canvas.width !== width || this.canvas.height !== height) {
            this.canvas.width = width;
            this.canvas.height = height;
          }
          context.drawImage(frame, 0, 0, width, height);
        } finally {
          frame.close();
        }
        this.onFrame();
      },
      error: (e) => {
        if (this.decoder === decoder && !this.closed) this.onError(e);
      },
    });
    decoder.configure({ codec, optimizeForLatency: true });
    this.decoder = decoder;
  }

  private stop() {
    if (this.decoder && this.decoder.state !== 'closed') this.decoder.close();
    this.decoder = null;
  }

  close() {
    this.closed = true;
    this.stop();
  }
}

// ---------------------------------------------------------------- Control messages

export const Action = { down: 0, up: 1, move: 2, hover: 7 } as const;
/** A finger that is not a real one of a touch screen. */
export const FINGER = -2;
export const MOUSE = -1;

const PASTE_LIMIT = (1 << 18) - 14; // bytes the server accepts for the clipboard

function message(size: number, fill: (v: DataView) => void): Uint8Array {
  const b = new Uint8Array(size);
  fill(view(b));
  return b;
}

/** x and y belong to a picture of this size; the server ignores the event if the device was rotated meanwhile. */
export interface Point {
  x: number;
  y: number;
  width: number;
  height: number;
}

function position(v: DataView, at: number, p: Point) {
  v.setInt32(at, Math.round(p.x));
  v.setInt32(at + 4, Math.round(p.y));
  v.setUint16(at + 8, p.width);
  v.setUint16(at + 10, p.height);
}

export const touchMessage = (action: number, pointer: number, p: Point) =>
  message(32, (v) => {
    v.setUint8(0, 2);
    v.setUint8(1, action);
    v.setBigInt64(2, BigInt(pointer));
    position(v, 10, p);
    v.setUint16(22, action === Action.down || action === Action.move ? 0xffff : 0); // pressure; 24: action button, 28: buttons
  });

/** dy > 0 = up, like a mouse wheel turned away from the user. */
export const scrollMessage = (p: Point, dx: number, dy: number) =>
  message(21, (v) => {
    const fixed = (n: number) => Math.round((Math.max(-16, Math.min(16, n)) / 16) * 0x7fff);
    v.setUint8(0, 3);
    position(v, 1, p);
    v.setInt16(13, fixed(dx));
    v.setInt16(15, fixed(dy));
  });

export const keyMessages = (keycode: number, meta = 0): Uint8Array[] =>
  [Action.down, Action.up].map((action) =>
    message(14, (v) => {
      v.setUint8(0, 0);
      v.setUint8(1, action);
      v.setInt32(2, keycode);
      v.setInt32(10, meta);
    }),
  );

/**
 * Plain characters are typed as keys. Everything else goes through the clipboard of the device, because its virtual keyboard has no
 * keys for it.
 */
export function textMessages(text: string): Uint8Array[] {
  text = text.replace(/\r\n?/g, '\n');
  if (/^[\x20-\x7e]*$/.test(text)) {
    const out: Uint8Array[] = [];
    for (let i = 0; i < text.length; i += 300) {
      const bytes = new TextEncoder().encode(text.slice(i, i + 300));
      const b = message(5 + bytes.length, (v) => {
        v.setUint8(0, 1);
        v.setUint32(1, bytes.length);
      });
      b.set(bytes, 5);
      out.push(b);
    }
    return out;
  }
  return [pasteMessage(text)];
}

/** Sets the clipboard of the device and pastes it. */
export function pasteMessage(text: string): Uint8Array {
  const bytes = new TextEncoder().encode(text);
  if (bytes.length > PASTE_LIMIT) throw new Error('The text is too long for the clipboard of the device.');
  const b = message(14 + bytes.length, (v) => {
    v.setUint8(0, 9);
    v.setUint8(9, 1);
    v.setUint32(10, bytes.length);
  });
  b.set(bytes, 14);
  return b;
}

// ---------------------------------------------------------------- Keys

export const KEY = { home: 3, back: 4, volume_up: 24, volume_down: 25, power: 26, menu: 82, recents: 187 } as const;

/** KeyboardEvent.code -> Android key code, for keys that are no text and for shortcuts. */
const CODES: Record<string, number> = {
  Enter: 66, NumpadEnter: 160, Tab: 61, Escape: 111, Backspace: 67, Delete: 112, Insert: 124, Home: 122, End: 123, PageUp: 92, PageDown: 93,
  ArrowUp: 19, ArrowDown: 20, ArrowLeft: 21, ArrowRight: 22, Space: 62,
  Comma: 55, Period: 56, Backquote: 68, Minus: 69, Equal: 70, BracketLeft: 71, BracketRight: 72, Backslash: 73, Semicolon: 74, Quote: 75, Slash: 76,
};
for (let i = 0; i < 26; i++) CODES['Key' + String.fromCharCode(65 + i)] = 29 + i;
for (let i = 0; i < 10; i++) CODES['Digit' + i] = 7 + i;
for (let i = 1; i <= 12; i++) CODES['F' + i] = 130 + i;

export const androidKey = (code: string): number | undefined => CODES[code];

export const metaState = (m: { shift?: boolean; alt?: boolean; ctrl?: boolean; meta?: boolean }) =>
  (m.shift ? 0x41 : 0) | (m.alt ? 0x12 : 0) | (m.ctrl ? 0x3000 : 0) | (m.meta ? 0x30000 : 0);
