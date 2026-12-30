from __future__ import annotations

from ezdxf import xclip
from ezdxf.lldxf.tags import Tags
from ezdxf.lldxf.types import dxftag
from ezdxf.math import OCS, Matrix44, Vec3

_NO_PLANE = 1e200


def clip(insert, record: dict, skipped) -> None:
    points = [Vec3(point) for point in record.get("boundary") or []]
    inverse = record.get("inv_block_xform") or []
    if len(points) < 2 or len(inverse) != 16:
        skipped["xclip:boundary_not_in_ir"] += 1
        return
    normal, elevation = record.get("normal") or (0, 0, 1), float(record.get("elevation") or 0.0)
    flat = [point.replace(z=elevation) for point in points]
    space_of_clip = next((ocs for ocs in (OCS(), OCS(normal)) if _same(
        ocs.points_to_wcs(flat), record.get("boundary_wcs") or [])), None)
    if space_of_clip is None:
        skipped["xclip:clip_space_not_in_ir"] += 1
        return
    path = xclip.XClip(insert)
    path.set_block_clipping_path(points)
    space = path.get_spatial_filter()
    space.dxf.update({"extrusion": normal,
                      "is_clipping_enabled": int(bool(record.get("enabled", True)))})
    for side in ("front", "back"):
        distance = record.get(side + "_clip")
        if distance is not None and abs(distance) < _NO_PLANE:
            space.dxf.set(f"has_{side}_clipping_plane", 1)
            space.dxf.set(f"{side}_clipping_plane_distance", distance)
            skipped[f"xclip:{side}_plane_is_dropped_by_autocad"] += 1
    space.set_inverse_insert_matrix(_from_rows(inverse))
    space.set_transform_matrix(_from_rows([
        *space_of_clip.ux, 0, *space_of_clip.uy, 0, *space_of_clip.uz, -elevation, 0, 0, 0, 1]))
    if record.get("inverted"):
        _invert(space, points)


def _same(points, others) -> bool:
    return all(a.isclose(b, rel_tol=1e-9, abs_tol=1e-6) for a, b in zip(points, others))


def _from_rows(values) -> Matrix44:
    return Matrix44([value for column in range(4) for value in values[column::4]])


def _invert(space, points) -> None:
    record = xclip.new_roundtrip_xrecord(space)
    for section in (xclip.ACAD_INVERTEDCLIP_ROUNDTRIP, xclip.ACAD_INVERTEDCLIP_ROUNDTRIP_COMPARE):
        record.set_section(section, Tags(dxftag(10, point) for point in points))
