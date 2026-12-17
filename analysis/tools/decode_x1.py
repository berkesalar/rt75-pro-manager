"""Decode a ry_upgrade resource as documented for another Rongyuan updater:
keep byte 0, drop the next 202 bytes; keep the last byte, drop the 202 before it; inflate raw DEFLATE.
Pure data processing."""
import hashlib
import sys
import zlib

src, out = sys.argv[1], sys.argv[2]
b = open(src, "rb").read()
PAD = 202
stream = b[:1] + b[1 + PAD:len(b) - 1 - PAD] + b[-1:]
d = zlib.decompressobj(-15)
fw = d.decompress(stream) + d.flush()
print(f"input {len(b)} -> deflate stream {len(stream)} -> {len(fw)} bytes; unused tail {len(d.unused_data)}; eof {d.eof}")
open(out, "wb").write(fw)
print("sha256", hashlib.sha256(fw).hexdigest().upper())
print("bytes 0..16:", fw[:16].hex(" "))
for off in (0x0, 0x5000):
    print(f"at 0x{off:X}:", fw[off:off + 16])
