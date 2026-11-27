r"""A mock Network Test .nup for the launcher tests (no game data): the container format Nup.cs reads, with a 'main' entry
that CLAIMS the Network Test exefs hash in its table of contents (the bytes are a dummy) and a stored regulation_nt.bin
whose sha256 is real.

  python -I make_mock_nup.py <out.nup> <regulation bytes text> [--wrong-main]
"""
import hashlib, struct, sys

GAME_SHA = '2ef7b7bcd78905f30069d03aa44e1e124d83bd83bdcc1766bd3d01ea2ad137a3'
out, reg = sys.argv[1], sys.argv[2].encode()
main_sha = bytes.fromhex('00' * 32 if '--wrong-main' in sys.argv else GAME_SHA)
main = b'not the real game code'
names = b'mainregulation_nt.bin'
data_at = 0x80
reg_at = data_at + len(main)
toc_at = reg_at + len(reg)
count, pool = 2, 0x30 + 2 * 0x50
toc = bytearray(pool + len(names))
struct.pack_into('<IIQQQ', toc, 0, 0x01434F54, 0, 0, count, pool)
toc[pool:] = names


def rec(i, name_at, name_len, size, off, sha):
    r = 0x30 + i * 0x50
    struct.pack_into('<IIQQQ', toc, r, name_at, name_len, size, off, size)
    toc[r + 0x20:r + 0x40] = sha
    toc[r + 0x40] = 0


rec(0, 0, 4, len(main), data_at, main_sha)
rec(1, 4, len(names) - 4, len(reg), reg_at, hashlib.sha256(reg).digest())
head = bytearray(0x80)
head[0:4] = b'NUP\x01'
struct.pack_into('<QQ', head, 8, toc_at, len(toc))
with open(out, 'wb') as f:
    f.write(bytes(head) + main + reg + bytes(toc))
