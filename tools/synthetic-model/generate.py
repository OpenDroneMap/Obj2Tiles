#!/usr/bin/env python3
"""Writes a synthetic textured OBJ model for measuring Obj2Tiles' time and memory.

The model is a z-up heightfield: a square grid of quads, two triangles each, one metre apart, with
rolling hills for heights. Its texture coordinates are laid out the way a photogrammetry texturer
lays them out: the grid is cut into square patches of quads, and each patch is mapped to its own
cell of one of the texture pages, the patches shuffled so that every part of the model uses every
page. The pages are PNG files of a flat pattern, which compress to well under a megabyte; the
memory a decoded page takes does not depend on how well it compresses.

Python 3 standard library only. See README.md for the measurements it is used for.
"""

import argparse
import math
import os
import random
import struct
import zlib


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("output", help="folder to write model.obj, model.mtl and the pages into")
    parser.add_argument("--triangles", type=int, default=1_000_000,
                        help="about how many triangles (default 1000000)")
    parser.add_argument("--pages", type=int, default=4, help="number of texture pages (default 4)")
    parser.add_argument("--page-size", type=int, default=8192,
                        help="width and height of a page in pixels (default 8192)")
    parser.add_argument("--patch", type=int, default=32,
                        help="quads along the side of a patch mapped to one cell of a page (default 32)")
    parser.add_argument("--seed", type=int, default=1, help="seed of the patch shuffle (default 1)")
    args = parser.parse_args()

    os.makedirs(args.output, exist_ok=True)
    quads = max(1, round(math.sqrt(args.triangles / 2)))
    for page in range(args.pages):
        write_page(os.path.join(args.output, page_name(page)), args.page_size, page)
    with open(os.path.join(args.output, "model.mtl"), "w") as mtl:
        for page in range(args.pages):
            mtl.write(f"newmtl page{page}\nKa 1 1 1\nKd 1 1 1\nmap_Kd {page_name(page)}\n\n")
    write_obj(os.path.join(args.output, "model.obj"), quads, args.pages, args.patch, args.seed)
    print(f"{2 * quads * quads} triangles, {args.pages} pages of {args.page_size}² in {args.output}")


def page_name(page):
    return f"page{page:03}.png"


def height(x, y):
    return 8 * math.sin(x * 0.021) * math.cos(y * 0.017) + 1.5 * math.sin(x * 0.13 + y * 0.09)


def write_obj(path, quads, pages, patch, seed):
    side = quads + 1
    patches_per_side = math.ceil(quads / patch)
    patches = [(px, py) for py in range(patches_per_side) for px in range(patches_per_side)]
    random.Random(seed).shuffle(patches)

    # Each page holds cells_per_side² cells; a patch's texture coordinates fill its cell but for a
    # margin, so that a chart's bleed never reaches its neighbour's.
    cells_per_page = math.ceil(len(patches) / pages)
    cells_per_side = math.ceil(math.sqrt(cells_per_page))
    cell = 1 / cells_per_side
    margin = cell * 0.02

    with open(path, "w", buffering=1 << 20) as obj:
        obj.write("mtllib model.mtl\no heightfield\n")
        for y in range(side):
            obj.write("".join(f"v {x} {y} {height(x, y):.3f}\n" for x in range(side)))

        texture_vertices = 0
        for page in range(pages):
            obj.write(f"usemtl page{page}\n")
            for index in range(page * cells_per_page, min(len(patches), (page + 1) * cells_per_page)):
                px, py = patches[index]
                slot = index - page * cells_per_page
                u0 = (slot % cells_per_side) * cell + margin
                v0 = (slot // cells_per_side) * cell + margin
                x0, y0 = px * patch, py * patch
                width, depth = min(patch, quads - x0), min(patch, quads - y0)
                step = (cell - 2 * margin) / patch

                # The patch's own texture vertices, (width + 1) by (depth + 1), row by row.
                lines = []
                for j in range(depth + 1):
                    v = v0 + j * step
                    lines.extend(f"vt {u0 + i * step:.6f} {v:.6f}\n" for i in range(width + 1))
                obj.write("".join(lines))

                lines = []
                for j in range(depth):
                    for i in range(width):
                        a = (y0 + j) * side + x0 + i + 1
                        b, c, d = a + 1, a + side + 1, a + side
                        ta = texture_vertices + j * (width + 1) + i + 1
                        tb, tc, td = ta + 1, ta + width + 2, ta + width + 1
                        lines.append(f"f {a}/{ta} {b}/{tb} {c}/{tc}\nf {a}/{ta} {c}/{tc} {d}/{td}\n")
                obj.write("".join(lines))
                texture_vertices += (width + 1) * (depth + 1)


def write_page(path, size, page):
    """An 8 bit RGB PNG of size² pixels: a checkerboard of 256 px squares over a gradient, its colours
    different for each page."""
    hue = [(page * 67) % 256, (page * 131 + 85) % 256, (page * 197 + 170) % 256]
    rows = []
    for phase in range(2):
        row = bytearray(1 + size * 3)  # filter type 0 (none), then the pixels
        for x in range(size):
            dark = ((x // 256) + phase) % 2 == 0
            shade = (x * 255) // max(1, size - 1)
            for channel in range(3):
                value = (hue[channel] + shade) % 256
                row[1 + x * 3 + channel] = value // 2 if dark else value
        rows.append(bytes(row))

    compressor = zlib.compressobj(6)
    chunks = []
    for start in range(0, size, 256):
        band = rows[(start // 256) % 2]
        chunks.append(compressor.compress(band * min(256, size - start)))
    chunks.append(compressor.flush())

    with open(path, "wb") as png:
        png.write(b"\x89PNG\r\n\x1a\n")
        write_chunk(png, b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0))
        write_chunk(png, b"IDAT", b"".join(chunks))
        write_chunk(png, b"IEND", b"")


def write_chunk(png, kind, data):
    png.write(struct.pack(">I", len(data)))
    png.write(kind)
    png.write(data)
    png.write(struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF))


if __name__ == "__main__":
    main()
