"""Prepare the original Arknights battle portals for the desktop overlay."""

from hashlib import sha256
from io import BytesIO
from math import cos, radians, sin
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile

import lz4.block
import UnityPy
from PIL import Image, ImageChops, ImageDraw
from UnityPy.enums.BundleFile import CompressionFlags
from UnityPy.helpers import CompressionHelper
from UnityPy.helpers.MeshHelper import MeshHandler


ARCHIVE_URL = (
    "https://ak.hycdn.cn/assetbundle/official/Android/assets/"
    "26-11-13-06-37-23-89286612/arts_effects_%5Bpack%5Dmap.dat"
)
BUNDLE_NAME = "arts/effects/[pack]map.ab"
BUNDLE_SIZE = 150923
BUNDLE_SHA256 = "9523834d9a8d3c7272e014a80364c54277262006eb6a9dd7305e41eca4399f8f"
PORTAL_MESH_ID = 1184876792812536572  # pPlane2, used by tile_end and tile_start.
PORTALS = {
    "blue": ("T_ending_A", "T_starting_Mask2"),
    "red": ("T_starting_A", "T_starting_Mask"),
}
OUTPUT = Path(__file__).resolve().parents[1] / "local-data" / "release-images" / "portals"
RENDER_SIZE = 512
YAW = radians(29)
PITCH = radians(24)


def read_extended_length(block, offset):
    length = 0
    while True:
        value = block[offset]
        length += value
        offset += 1
        if value != 255:
            return length, offset


def decompress_lz4ak(data, size):
    # The client uses reversed token nibbles and big-endian match offsets in its LZ4 blocks.
    block = bytearray(data)
    offset = 0
    written = 0
    while offset < len(block):
        literals, match = block[offset] & 15, block[offset] >> 4
        block[offset] = (literals << 4) | match
        offset += 1
        if literals == 15:
            extra, offset = read_extended_length(block, offset)
            literals += extra
        offset += literals
        written += literals
        if written == size:
            break
        block[offset], block[offset + 1] = block[offset + 1], block[offset]
        offset += 2
        if match == 15:
            extra, offset = read_extended_length(block, offset)
            match += extra
        written += match + 4
    return lz4.block.decompress(block, uncompressed_size=size)


def download_bundle():
    with urlopen(ARCHIVE_URL, timeout=30) as response:
        archive_bytes = response.read(BUNDLE_SIZE + 1)
    with ZipFile(BytesIO(archive_bytes)) as archive:
        entry = archive.getinfo(BUNDLE_NAME)
        if entry.file_size != BUNDLE_SIZE:
            raise ValueError("Unexpected map effect bundle size.")
        bundle = archive.read(entry)
    if sha256(bundle).hexdigest() != BUNDLE_SHA256:
        raise ValueError("Map effect bundle SHA-256 verification failed.")
    return bundle


def project(position):
    # Use an orthographic desktop view that shows the top and both sides.
    x, y, z = position
    horizontal = cos(YAW) * x - sin(YAW) * z
    forward = sin(YAW) * x + cos(YAW) * z
    vertical = -cos(PITCH) * y + sin(PITCH) * forward
    depth = sin(PITCH) * y + cos(PITCH) * forward
    center = RENDER_SIZE / 2
    return center + 3.4 * horizontal, center + 3.4 * vertical, depth


def texture_transform(points, texels):
    # Pillow wants an inverse affine map from screen coordinates to source texels.
    x0, y0 = points[0]
    dx1, dy1 = points[1][0] - x0, points[1][1] - y0
    dx2, dy2 = points[2][0] - x0, points[2][1] - y0
    determinant = dx1 * dy2 - dx2 * dy1
    if abs(determinant) < 0.001:
        return None

    coefficients = []
    for first, second, third in zip(*texels):
        step1, step2 = second - first, third - first
        along_x = (step1 * dy2 - step2 * dy1) / determinant
        along_y = (step2 * dx1 - step1 * dx2) / determinant
        coefficients.extend((along_x, along_y, first - along_x * x0 - along_y * y0))
    return coefficients


def render_portal(mesh, texture):
    vertices = [project(position) for position in mesh.m_Vertices]
    texels = [(u * texture.width, (1 - v) * texture.height) for u, v in mesh.m_UV0]
    faces = []
    for submesh in mesh.get_triangles():
        for triangle in submesh:
            points = [vertices[i][:2] for i in triangle]
            coefficients = texture_transform(points, [texels[i] for i in triangle])
            if coefficients is not None:
                depth = sum(vertices[i][2] for i in triangle)
                faces.append((depth, points, coefficients))

    # Draw the far edges first so the front of the transparent cube stays visible.
    portal = Image.new("RGBA", (RENDER_SIZE, RENDER_SIZE))
    for _, points, coefficients in sorted(faces, key=lambda face: face[0]):
        face = texture.transform(portal.size, Image.Transform.AFFINE, coefficients, Image.Resampling.BILINEAR)
        mask = Image.new("L", portal.size)
        ImageDraw.Draw(mask).polygon(points, fill=255)
        face.putalpha(ImageChops.multiply(face.getchannel("A"), mask))
        portal.alpha_composite(face)
    return portal.resize((256, 256), Image.Resampling.LANCZOS)


def main():
    CompressionHelper.DECOMPRESSION_MAP[CompressionFlags.LZHAM] = decompress_lz4ak
    bundle = UnityPy.load(download_bundle())
    mesh_asset = next(asset for asset in bundle.objects if asset.path_id == PORTAL_MESH_ID)
    mesh = MeshHandler(mesh_asset.parse_as_object())
    mesh.process()
    textures = {
        asset.peek_name(): asset
        for asset in bundle.objects
        if asset.type.name == "Texture2D"
    }

    OUTPUT.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=OUTPUT.parent.parent) as temporary:
        staged = Path(temporary)
        files = []
        for color, (marking, light) in PORTALS.items():
            texture = textures[marking].parse_as_object().image
            render_portal(mesh, texture).save(staged / f"{color}.png")
            textures[light].parse_as_object().image.save(staged / f"{light}.png")
            files.extend((f"{color}.png", f"{light}.png"))
        for name in files:
            (staged / name).replace(OUTPUT / name)
    print(f"Exported two portal models and their light textures to {OUTPUT}")


if __name__ == "__main__":
    main()
