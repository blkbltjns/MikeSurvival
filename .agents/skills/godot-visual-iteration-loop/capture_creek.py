"""Extract the four recorded parents for StageBReceiverTests. Only reads the archive."""
import argparse
from pathlib import Path
import struct


def capture(path):
    size = path.stat().st_size
    with path.open("rb") as source:
        def read(fmt):
            layout = struct.Struct("<" + fmt)
            return layout.unpack(source.read(layout.size))

        magic, version, seed, day, minute, weather, basin, elapsed, length = read("6iqdq")
        if (magic, version, length, elapsed) != (0x4D534757, 38, size, 0):
            raise ValueError("Expected a complete v38 startup basin")
        if (seed, day, minute, weather, basin) != (20260412, 121, 450, 0, 0x34FFFFFFD7):
            raise ValueError("Wrong creek or epoch")
        width, height, count, _ = read("3iq")
        ox, oz, dx, *_ = read("8d")
        if dx != 2:
            raise ValueError("Expected two-metre parents")
        read("8q4i")
        if read("?")[0]:
            read("2q")
        if read("?")[0]:
            read("2d")

        def array(stride):
            n, = read("i")
            start = source.tell()
            if n < 0 or start + stride*n > size:
                raise ValueError("Invalid array length")
            source.seek(start + stride*n)

            def at(index, fmt):
                if index < 0 or stride*index + struct.calcsize("<" + fmt) > n*stride:
                    raise ValueError("Invalid array index")
                source.seek(start + stride*index)
                return read(fmt)
            return at

        array(4)  # outlet indices
        array(16)  # land tiles
        pages, profile, cells = array(4), array(4), array(20)
        for x, z in [(-5342, 3372), (-5342, 3370), (-5340, 3372), (-5340, 3370)]:
            i, j = int((x-ox)//dx), int((z-oz)//dx)
            if not (0 <= i < width and 0 <= j < height):
                raise ValueError("Point outside basin")
            page, = pages((j//27)*((width+26)//27) + i//27, "i")
            cell = page-1 + 27*(j%27) + i%27
            if page <= 0 or cell >= count:
                raise ValueError("Missing page")
            elevation, cover, d50 = cells(cell, "ff8xf")
            ref, = profile(cell, "I")
            if not ref or profile(ref, "I") != (4,):
                raise ValueError("Expected a 4x4 channel profile")
            offsets = profile(ref + 1 + 4*4 + 2*4*4, "16f")
            print(f"            ({x}, {z}, {elevation:.9g}f, {cover:.9g}f, {d50:.9g}f,")
            for k in range(0, 16, 4):
                row = ", ".join(f"{v:.9g}f" for v in offsets[k:k+4])
                print(("                [" if k == 0 else "                 ") + row +
                      ("])," if k == 12 else ","))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    capture(parser.parse_args().archive)
