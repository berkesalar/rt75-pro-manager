"""Decode Thumb TBB/TBH jump tables in the image. usage: jt.py image tbb|tbh <table_addr> <count> <first_case>"""
import struct
import sys

img = open(sys.argv[1], "rb").read()
kind, tab, count, first = sys.argv[2], int(sys.argv[3], 16), int(sys.argv[4]), int(sys.argv[5], 0)
BASE = 0x08000000
o = tab - BASE
for i in range(count):
    if kind == "tbb":
        v = img[o + i]
    else:
        v = struct.unpack_from("<H", img, o + 2 * i)[0]
    print(f"case 0x{first + i:02X} -> 0x{tab + 2 * v:08X}")
