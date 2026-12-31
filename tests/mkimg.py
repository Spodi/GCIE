"""Builds small synthetic test files:
- test.gcm: a GameCube image with embedded TGCs, also as CISO, GCZ and RVZ, and one of the TGCs as standalone.tgc
- roms.gcm: ROMs in every byte order
- traversal.gcm, paths.gcm, names.gcm: names that lead out of the output folder, lead to the same file or are not possible on Windows
- plain.arc, packed.szs, packed.szp: a RARC archive, plain and compressed with Yaz0 and Yay0
- archives.gcm, archives.gcz: an image with archives in it

Usage: python3 -I mkimg.py <outdir>

The ROMs are random data with a plausible N64 header. Used by Test-Build.ps1, Test-Module.ps1 and test_webapp.py.
"""
import hashlib
import os
import struct
import sys
import zlib


def rom(name, code):
    h = bytearray(0x40)
    h[0:4] = bytes([0x80, 0x37, 0x12, 0x40])
    h[4:8] = struct.pack('>I', 0x0F)
    h[8:12] = struct.pack('>I', 0x80000400)
    h[12:16] = bytes([0, 0, 20, ord('K')])
    h[0x20:0x34] = name.encode('ascii').ljust(20, b' ')
    h[0x3B:0x3F] = code.encode('ascii')
    return bytes(h) + os.urandom(4096 - 0x40)


def build_fst(tree, offsets):
    """tree: list of (name, children|bytes). offsets: name-path -> absolute (stored) offset.
    Returns (fst bytes, list of (path, data))."""
    entries = []
    names = bytearray()
    files = []

    def add_name(n):
        off = len(names)
        names.extend(n.encode('shift_jis') + b'\0')
        return off

    entries.append(None)  # root placeholder

    def walk(items, parent, prefix):
        for name, val in items:
            if isinstance(val, list):
                idx = len(entries)
                entries.append(['d', add_name(name), parent, 0])
                walk(val, idx, prefix + name + '/')
                entries[idx][3] = len(entries)
            else:
                path = prefix + name
                entries.append(['f', add_name(name), offsets[path], len(val)])
                files.append((path, val))

    walk(tree, 0, '')
    out = bytearray(struct.pack('>BBHII', 1, 0, 0, 0, len(entries)))
    for e in entries[1:]:
        flag = 1 if e[0] == 'd' else 0
        out += struct.pack('>I', (flag << 24) | e[1]) + struct.pack('>II', e[2], e[3])
    return bytes(out + names), files


def layout(tree, base, align=0x100):
    offsets = {}
    pos = base

    def walk(items, prefix):
        nonlocal pos
        for name, val in items:
            if isinstance(val, list):
                walk(val, prefix + name + '/')
            else:
                pos = (pos + align - 1) // align * align
                offsets[prefix + name] = pos
                pos += len(val)

    walk(tree, '')
    return offsets, pos


def tgc(tree):
    """Standalone TGC bytes. File area is virtual at 0x10000000."""
    virt = 0x10000000
    # FST at 0x100 relative; compute size first with dummy offsets
    offs0, _ = layout(tree, 0)
    fst0, _ = build_fst(tree, {k: 0 for k in offs0})
    fst_off = 0x100
    area = (fst_off + len(fst0) + 0x7FFF) // 0x8000 * 0x8000
    offs, end = layout(tree, virt)
    fst, files = build_fst(tree, offs)
    img = bytearray(end - virt + area)
    hdr = bytearray(0x38)
    hdr[0:4] = bytes([0xAE, 0x0F, 0x38, 0xA2])
    struct.pack_into('>I', hdr, 8, 0x8000)
    struct.pack_into('>III', hdr, 0x10, fst_off, len(fst), len(fst))
    struct.pack_into('>I', hdr, 0x24, area)
    struct.pack_into('>I', hdr, 0x34, virt)
    img[0:0x38] = hdr
    img[fst_off:fst_off + len(fst)] = fst
    for path, data in files:
        o = offs[path] - virt + area
        img[o:o + len(data)] = data
    return bytes(img)


def gcm(tree, code=b'GZLP', name='TEST DISC'):
    offs0, _ = layout(tree, 0)
    fst0, _ = build_fst(tree, {k: 0 for k in offs0})
    fst_off = 0x2440
    base = (fst_off + len(fst0) + 0x7FFF) // 0x8000 * 0x8000
    offs, end = layout(tree, base, 0x8000)
    fst, files = build_fst(tree, offs)
    img = bytearray(end)
    img[0:4] = code
    img[4:6] = b'01'
    img[0x1C:0x20] = bytes([0xC2, 0x33, 0x9F, 0x3D])
    nm = name.encode('shift_jis' if code[3:4] == b'J' else 'cp1252')
    img[0x20:0x20 + len(nm)] = nm
    struct.pack_into('>III', img, 0x424, fst_off, len(fst), len(fst))
    img[fst_off:fst_off + len(fst)] = fst
    for path, data in files:
        img[offs[path]:offs[path] + len(data)] = data
    return bytes(img)


def ciso(data, block=0x1000):
    """Leaves out the blocks that only consist of zeros."""
    blocks = [data[i:i + block].ljust(block, b'\0') for i in range(0, len(data), block)]
    used = [any(b) for b in blocks]
    assert not all(used)
    return (b'CISO' + struct.pack('<I', block) + bytes(used)).ljust(0x8000, b'\0') + b''.join(b for b, u in zip(blocks, used) if u)


def gcz(data, block=0x1000):
    """Compresses every block on its own, or stores it unchanged if that would not be smaller."""
    pointers, checksums, stored = [], [], bytearray()
    for i in range(0, len(data), block):
        plain = data[i:i + block].ljust(block, b'\0')
        packed = zlib.compress(plain, 9)
        is_plain = len(packed) >= block
        pointers.append(len(stored) | is_plain << 63)
        part = plain if is_plain else packed
        checksums.append(zlib.adler32(part))
        stored += part
    assert any(p >> 63 for p in pointers) and not all(p >> 63 for p in pointers)
    count = len(pointers)
    return (struct.pack('<IIQQII', 0xB10BC001, 0, len(stored), len(data), block, count)
            + struct.pack(f'<{count}Q', *pointers) + struct.pack(f'<{count}I', *checksums) + stored)


SEED = bytes(range(1, 69))


def junk(skip, count):
    """The random numbers that fill the unused space of a disc, generated from SEED."""
    values = list(struct.unpack('>17I', SEED))
    for i in range(17, 521):
        values.append((values[i - 17] << 23 & 0xFFFFFFFF) ^ values[i - 16] >> 9 ^ values[i - 1])
    out = bytearray()
    for step in range((skip + count) // 2084 + 5):
        if step >= 4:
            for v in values:
                out += bytes([v >> 24, v >> 18 & 0xFF, v >> 8 & 0xFF, v & 0xFF])
        for i in range(521):
            values[i] ^= values[i - 32]
    return bytes(out[skip:skip + count])


def rvz(data, junk_start, junk_size, group=0x8000):
    """Uses all ways to store a group. Python can't compress Zstandard, so only blocks that are stored unchanged are used."""
    def zstandard(plain):
        return struct.pack('<IBBI', 0xFD2FB528, 0x80, 0x50, len(plain)) + (len(plain) << 3 | 1).to_bytes(3, 'little') + plain

    blocks = [data[i:i + group] for i in range(0, len(data), group)]
    entries, stored, used = bytearray(), bytearray(), set()
    first = 0x48 + 0xDC
    for number, plain in enumerate(blocks):
        start = junk_start - number * group
        packed = 0
        if not any(plain):
            part, flag, kind = b'', 0, 'zeros'
        elif 0 <= start < group:
            assert plain[start:start + junk_size] == junk(start, junk_size)
            part = struct.pack('>I', start) + plain[:start] + struct.pack('>I', junk_size | 1 << 31) + SEED
            part += struct.pack('>I', len(plain) - start - junk_size) + plain[start + junk_size:]
            packed = len(part)
            part, flag, kind = zstandard(part), 1 << 31, 'junk'
        elif number % 2:
            part, flag, kind = plain, 0, 'unchanged'
        else:
            part, flag, kind = zstandard(plain), 1 << 31, 'compressed'
        used.add(kind)
        entries += struct.pack('>III', (first + len(stored)) // 4, len(part) | flag, packed)
        stored += part + bytes(-len(part) % 4)
    assert len(used) == 4, used
    raw = zstandard(struct.pack('>QQII', 0x80, len(data) - 0x80, 0, len(blocks)))
    table = zstandard(entries)
    raw_offset = first + len(stored)
    disc = struct.pack('>IIiI', 1, 5, 5, group) + data[:0x80] + struct.pack('>IIQ', 0, 0x30, 0) + hashlib.sha1(b'').digest()
    disc += struct.pack('>IQIIQI', 1, raw_offset, len(raw), len(blocks), raw_offset + len(raw), len(table)) + bytes(8)
    size = raw_offset + len(raw) + len(table)
    head = b'RVZ\x01' + struct.pack('>III', 0x01000000, 0x00030000, len(disc)) + hashlib.sha1(disc).digest() + struct.pack('>QQ', len(data), size)
    return head + hashlib.sha1(head).digest() + disc + stored + raw + table


def matches(data):
    """The steps of Yaz0 and Yay0 with the longest match for every position: (byte, None) or (length, distance)."""
    pos = 0
    while pos < len(data):
        length, distance = 0, 0
        for start in range(max(0, pos - 0x1000), pos):
            n = 0
            while n < 0x111 and pos + n < len(data) and data[start + n] == data[pos + n]:
                n += 1
            if n > length:
                length, distance = n, pos - start - 1
        if length < 3:
            yield data[pos], None
            pos += 1
        else:
            yield length, distance
            pos += length


def compress(data, sorted_parts):
    """Yay0 stores codes, copies and single bytes in three parts, Yaz0 mixes them: every code is followed by its 8 steps."""
    codes, copies, single, mixed = bytearray(), bytearray(), bytearray(), bytearray()
    steps = list(matches(data))
    for i in range(0, len(steps), 8):
        code = sum(0x80 >> bit for bit, (_, distance) in enumerate(steps[i:i + 8]) if distance is None)
        codes.append(code)
        mixed.append(code)
        for value, distance in steps[i:i + 8]:
            if distance is None:
                pair, extra = b'', bytes([value])
            elif value < 0x12:
                pair, extra = struct.pack('>H', (value - 2) << 12 | distance), b''
            else:
                pair, extra = struct.pack('>H', distance), bytes([value - 0x12])
            copies += pair
            single += extra
            mixed += pair + extra
    if not sorted_parts:
        return b'Yaz0' + struct.pack('>I', len(data)) + bytes(8) + mixed
    codes += bytes(-len(codes) % 4)
    start = 16 + len(codes)
    return b'Yay0' + struct.pack('>III', len(data), start, start + len(copies)) + codes + copies + single


def yaz0(data):
    return compress(data, False)


def yay0(data):
    return compress(data, True)


def rarc(tree, root='archive'):
    """tree: list of (name, children|bytes), like for the images."""
    names = bytearray(b'.\0..\0')
    nodes = []
    entries = []
    data = bytearray()

    def add_name(n):
        off = len(names)
        names.extend(n.encode('shift_jis') + b'\0')
        return off

    def name_hash(n):
        h = 0
        for c in n.encode('shift_jis'):
            h = (h * 3 + c) & 0xFFFF
        return h

    def add_folder(name, items, parent):
        index = len(nodes)
        nodes.append(None)
        first = len(entries)
        entries.extend([None] * (len(items) + 2))
        nodes[index] = struct.pack('>4sIHHI', b'ROOT' if parent < 0 else name.upper().encode('shift_jis')[:4].ljust(4),
                                   add_name(name), name_hash(name), len(items) + 2, first)
        for i, (n, val) in enumerate(items):
            if isinstance(val, list):
                entry = (0xFFFF, name_hash(n), 0x02 << 24 | add_name(n), add_folder(n, val, index), 0x10, 0)
            else:
                flags = {b'Yaz0': 0x95, b'Yay0': 0x15}.get(val[:4], 0x11)
                entry = (first + i, name_hash(n), flags << 24 | add_name(n), len(data), len(val), 0)
                data.extend(val + bytes(-len(val) % 32))
            entries[first + i] = struct.pack('>HHIIII', *entry)
        for i, (n, off, target) in enumerate([('.', 0, index), ('..', 2, parent & 0xFFFFFFFF)]):
            entries[first + len(items) + i] = struct.pack('>HHIIII', 0xFFFF, name_hash(n), 0x02 << 24 | off, target, 0x10, 0)
        return index

    add_folder(root, tree, -1)
    node_table = b''.join(nodes)
    node_table += bytes(-len(node_table) % 32)
    entry_table = b''.join(entries)
    entry_table += bytes(-len(entry_table) % 32)
    name_table = bytes(names) + bytes(-len(names) % 32)
    entries_offset = 0x20 + len(node_table)
    names_offset = entries_offset + len(entry_table)
    data_offset = names_offset + len(name_table)
    head = struct.pack('>4sIIIIIII', b'RARC', 0x20 + data_offset + len(data), 0x20, data_offset, len(data), len(data), 0, 0)
    head += struct.pack('>IIIIIIHBBI', len(nodes), 0x20, len(entries), entries_offset, len(name_table), names_offset, len(entries), 1, 0, 0)
    return head + node_table + entry_table + name_table + bytes(data)


out = sys.argv[1]
os.makedirs(out, exist_ok=True)
inner = [('zlp_f.n64', rom('THE LEGEND OF ZELDA', 'NZLP')), ('sub', [('a.bin', os.urandom(300))])]
nested = [('deep.tgc', tgc([('urazlp_f.n64', rom('ZELDA MASTER QUEST', 'NZLP'))])), ('x.txt', b'hello')]
tree = [
    ('opening.bnr', os.urandom(1000) + junk(1000, 5496)),  # the junk data is for the RVZ image
    ('tgc', [
        ('zelda.tgc', tgc(inner)),
        ('Nested.TGC', tgc(nested)),
        ('broken.tgc', b'\0' * 0x100),
    ]),
    ('ファイル', [('日本語.txt', 'テスト'.encode('utf-8'))]),
    ('zelda2e.n64', rom('ZELDA MAJORA\'S MASK', 'NZSE')),
]
image = gcm(tree, name='TÉST DISC')
with open(os.path.join(out, 'test.gcm'), 'wb') as f:
    f.write(image)
with open(os.path.join(out, 'test.ciso'), 'wb') as f:
    f.write(ciso(image))
with open(os.path.join(out, 'test.gcz'), 'wb') as f:
    f.write(gcz(image))
with open(os.path.join(out, 'test.rvz'), 'wb') as f:
    f.write(rvz(image + bytes(0x10000), image.index(junk(1000, 5496)), 5496))
# ROMs in every byte order, named with the wrong extension, to test the extension by content
big = rom('ZELDA BYTE ORDER', 'NZLE')
swapped = b''.join(big[i + 1:i + 2] + big[i:i + 1] for i in range(0, len(big), 2))
words = b''.join(big[i:i + 4][::-1] for i in range(0, len(big), 4))
rom_tree = [
    ('native.v64', big),            # big-endian -> .z64
    ('swapped.n64', swapped),       # byte-swapped -> .v64
    ('words.z64', words),           # word-swapped -> .n64
    ('unknown.n64', b'\0' * 4096),  # unknown -> stays .n64
]
with open(os.path.join(out, 'roms.gcm'), 'wb') as f:
    f.write(gcm(rom_tree, name='ROM TEST'))
# Names with ".." that would lead out of the output folder
traversal_tree = [
    ('ok.bin', b'ok'),
    ('..', [('escape.bin', b'escape'), ('TRAVOUT', [('x.bin', b'x')])]),
]
with open(os.path.join(out, 'traversal.gcm'), 'wb') as f:
    f.write(gcm(traversal_tree, name='TRAVERSAL TEST'))
# Different names that lead to the same file: with "." and "..", on Windows also with a dot at the end or another case
paths_tree = [
    ('a', [('.', [('b.bin', b'dot')]), ('..', [('b.bin', b'dots')]), ('b.bin', b'normal')]),
    ('c:d.bin', b'colon'),
    ('e.bin.', b'dot at the end'),
    ('e.bin', b'no dot'),
    ('Same.bin', b'first'),
    ('same.bin', b'second'),
]
with open(os.path.join(out, 'paths.gcm'), 'wb') as f:
    f.write(gcm(paths_tree, name='PATHS TEST'))
# Only used by test_webapp.py: names that differ only in case or are not allowed on Windows, an empty folder
names_tree = [
    ('empty', []),
    ('Same.bin', b'first'),
    ('same.bin', b'second'),
    ('what?.txt', b'question'),
    ('nothing.bin', b''),
]
with open(os.path.join(out, 'names.gcm'), 'wb') as f:
    f.write(gcm(names_tree, name='NAMES TEST'))
with open(os.path.join(out, 'standalone.tgc'), 'wb') as f:
    f.write(tgc(inner))
# Long repetitions, one of them overlapping itself, and data that can't be compressed. A file compressed on its own.
text = b'Text that is repeated. ' * 20 + b'\0' * 1000 + b'end'
archive = rarc([
    ('text.txt', text),
    ('sub', [('deeper', [('\u65e5\u672c\u8a9e.bin', os.urandom(500))]), ('packed.bin', yaz0(text))]),
    ('empty', []),
    ('nothing.bin', b''),
])
# Only used by test_webapp.py: archives inside of an image, one in another one, and a file that only has the extension
archive_tree = [
    ('arc', [('plain.arc', archive), ('packed.SZS', yaz0(archive)), ('old.szp', yay0(archive)), ('other.arc', b'something else' * 10)]),
    ('outer.arc', rarc([('inner.szs', yaz0(archive)), ('note.txt', b'outer')])),
]
with open(os.path.join(out, 'archives.gcm'), 'wb') as f:
    f.write(gcm(archive_tree, name='ARCHIVE TEST'))
with open(os.path.join(out, 'archives.gcz'), 'wb') as f:
    f.write(gcz(gcm(archive_tree, name='ARCHIVE TEST'), 0x200))
with open(os.path.join(out, 'plain.arc'), 'wb') as f:
    f.write(archive)
with open(os.path.join(out, 'packed.szs'), 'wb') as f:
    f.write(yaz0(archive))
with open(os.path.join(out, 'packed.szp'), 'wb') as f:
    f.write(yay0(archive))
print('ok')
