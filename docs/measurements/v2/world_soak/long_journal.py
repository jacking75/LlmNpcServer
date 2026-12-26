"""2 GB 를 넘는 저널을 만든다. 진짜 저널의 앞 절반을 되풀이해 늘리고 뒤 절반을 2 GB 너머에 둔다.
되풀이한 기록은 이미 지난 순번이라 원장을 움직이지 않는다 — 되살린 해시가 원래 저널의 것과 같아야 한다.

  python long_journal.py <원래 저널> <만들 파일> 2200000000
"""
import struct, sys
src, dst, least = sys.argv[1], sys.argv[2], int(sys.argv[3])
data = open(src, "rb").read()
head = 8 + 1 + data[8] + 4 + 8 + 4
at, cut = head, None
while at < len(data):
    magic, length = struct.unpack_from("<Ii", data, at)
    assert magic == 0x4657504E
    if cut is None and at > len(data) // 2:
        cut = at
    at += 12 + length
first, rest = memoryview(data)[head:cut], memoryview(data)[cut:]
with open(dst, "wb") as f:
    f.write(data[:head]); f.write(first); n = 1
    while f.tell() < least:
        f.write(first); n += 1
    beyond = f.tell(); f.write(rest)
    print("bytes", f.tell(), "copies", n, "rest starts at", beyond)
