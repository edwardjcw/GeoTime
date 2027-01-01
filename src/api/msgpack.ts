// ─── MessagePack Number Arrays ──────────────────────────────────────────────
// Decodes the one shape the /api/state/*/binary endpoints return: a flat array
// of numbers (float[] or ushort[]). Anything else is rejected so the caller can
// fall back to JSON.

type NumberArray = Float32Array | Uint16Array;

export function decodeNumberArray<T extends NumberArray>(
  buf: ArrayBuffer,
  create: (length: number) => T,
): T {
  const view = new DataView(buf);
  let pos = 0;

  const header = view.getUint8(pos++);
  let length: number;
  if (header >= 0x90 && header <= 0x9f) {
    length = header & 0x0f;
  } else if (header === 0xdc) {
    length = view.getUint16(pos);
    pos += 2;
  } else if (header === 0xdd) {
    length = view.getUint32(pos);
    pos += 4;
  } else {
    throw new Error(`MessagePack: expected an array, got 0x${header.toString(16)}`);
  }
  // Every element takes at least one byte; reject before allocating.
  if (length > buf.byteLength - pos) throw new Error('MessagePack: array is truncated');

  const out = create(length);
  for (let i = 0; i < length; i++) {
    const tag = view.getUint8(pos++);
    if (tag === 0xca) { out[i] = view.getFloat32(pos); pos += 4; }
    else if (tag <= 0x7f) { out[i] = tag; }
    else if (tag === 0xcc) { out[i] = view.getUint8(pos); pos += 1; }
    else if (tag === 0xcd) { out[i] = view.getUint16(pos); pos += 2; }
    else if (tag === 0xce) { out[i] = view.getUint32(pos); pos += 4; }
    else if (tag === 0xcb) { out[i] = view.getFloat64(pos); pos += 8; }
    else if (tag >= 0xe0) { out[i] = tag - 0x100; }
    else if (tag === 0xd0) { out[i] = view.getInt8(pos); pos += 1; }
    else if (tag === 0xd1) { out[i] = view.getInt16(pos); pos += 2; }
    else if (tag === 0xd2) { out[i] = view.getInt32(pos); pos += 4; }
    else throw new Error(`MessagePack: unsupported element 0x${tag.toString(16)}`);
  }
  if (pos !== buf.byteLength) throw new Error('MessagePack: unexpected trailing data');
  return out;
}
