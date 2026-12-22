#!/usr/bin/env python
"""
run_route.py -- Execute a single non-AutoCAD route against an input file.

This is the real per-route work engine. Each route does a genuine read/analyze
operation with its mandated library and emits a structured JSON result.

The DWG routes (`dwg_truth_autocad`, `dwg_libredwg_sidecar`) are not handled
here: autocad-mcp.exe runs them itself, because they need a program, not a
Python library.

Contract:
  - Input files are treated READ-ONLY. Nothing here writes back to the input.
  - `parametric_rebuild` is the only generative route; it writes a NEW artifact
    under an explicit --out path (never near the input).
  - On a missing required tool, exits 3 with status=unavailable (no fake pass).
  - On an input that is not given or does not exist, exits 4.
  - On an input that the library cannot read, exits 5 with status=error.

Usage:
  python run_route.py --route dxf_fast_secondary --input model.dxf
  python run_route.py --route parametric_rebuild --out box.step
  python run_route.py --probe
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from importlib import metadata

PROBES_AT_ONCE = 6


_answers = None


def keep_stdout_for_the_answer():
    global _answers
    _answers = os.fdopen(os.dup(1), "w")
    sink = os.open(os.devnull, os.O_WRONLY)
    os.dup2(sink, 1)
    os.dup2(sink, 2)


def emit(payload, code=0):
    print(json.dumps(payload, indent=1, default=str), file=_answers, flush=True)
    sys.exit(code)


def need_input(path, route):
    if not path:
        emit({"route": route, "status": "error",
              "error": "input_required",
              "detail": f"{route} requires --input <file>"}, 4)
    if not os.path.exists(path):
        emit({"route": route, "status": "error",
              "error": "input_not_found", "detail": path}, 4)


def unavailable(route, tool, err):
    emit({"route": route, "status": "unavailable",
          "missing_tool": tool, "import_error": err}, 3)


def _router_runs_dir():
    return os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "runs"))


def _libredwg_search_dirs(libredwg_bin=None):
    dirs = []
    if libredwg_bin:
        dirs.append(libredwg_bin)
    dirs.extend([
        os.environ.get("ARIADNE_LIBREDWG_BIN_DIR"),
        r"D:\10_data\25_toolkits\libredwg\bin",
        r"C:\msys64\mingw64\bin",
        r"C:\msys64\ucrt64\bin",
    ])
    return [d for d in dirs if d]


def _find_cli(names, search_dirs):
    for d in search_dirs:
        for name in names:
            candidate = os.path.join(d, name)
            if os.path.exists(candidate):
                return candidate
    for name in names:
        found = shutil.which(name)
        if found:
            return found
    return None


def resolve_libredwg_tools(libredwg_bin=None):
    search_dirs = _libredwg_search_dirs(libredwg_bin)
    return {
        "dwgread": _find_cli(["dwgread.exe", "dwgread"], search_dirs),
        "dwg2dxf": _find_cli(["dwg2dxf.exe", "dwg2dxf"], search_dirs),
        "search_dirs": search_dirs,
    }


def _summarize_process(name, cmd, proc):
    return {
        "name": name,
        "command": cmd,
        "exit_code": proc.returncode,
        "stdout_tail": "\n".join((proc.stdout or "").splitlines()[-20:]),
        "stderr_tail": "\n".join((proc.stderr or "").splitlines()[-20:]),
    }


def _run_libredwg_command(name, cmd, runner):
    proc = runner(cmd, capture_output=True, text=True, timeout=120,
                  check=False)
    return _summarize_process(name, cmd, proc)


def run_libredwg_sidecar(input_path, run_root=None, libredwg_bin=None,
                         runner=subprocess.run, stamp=None):
    route = "dwg_libredwg_sidecar"
    if not input_path:
        return {"route": route, "status": "error",
                "error": "input_required",
                "detail": f"{route} requires --input <file>"}
    if not os.path.exists(input_path):
        return {"route": route, "status": "error",
                "error": "input_not_found", "detail": input_path}

    tools = resolve_libredwg_tools(libredwg_bin)
    if not tools["dwgread"]:
        return {"route": route, "status": "unavailable",
                "missing_tool": "dwgread",
                "detail": "LibreDWG dwgread CLI not found in sidecar bin, "
                          "ARIADNE_LIBREDWG_BIN_DIR, known MSYS2 paths, or PATH.",
                "searched": tools["search_dirs"]}

    if stamp is None:
        stamp = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S")
    run_root = run_root or _router_runs_dir()
    run_dir = os.path.join(run_root, f"{route}_{stamp}")
    os.makedirs(run_dir, exist_ok=True)

    json_out = os.path.join(run_dir, "libredwg_extract.json")
    dxf_out = os.path.join(run_dir, "libredwg_export.dxf")
    commands = []
    commands.append(_run_libredwg_command(
        "dwgread_json",
        [tools["dwgread"], "-O", "JSON", "-o", json_out, input_path],
        runner))
    if commands[-1]["exit_code"] != 0:
        return {"route": route, "status": "error",
                "error": "libredwg_json_failed",
                "input": input_path, "run_dir": run_dir,
                "sidecar_process": True,
                "tool_paths": {k: v for k, v in tools.items() if k != "search_dirs"},
                "commands": commands}

    commands.append(_run_libredwg_command(
        "dwgread_dxf",
        [tools["dwgread"], "-O", "DXF", "-o", dxf_out, input_path],
        runner))
    if commands[-1]["exit_code"] != 0:
        return {"route": route, "status": "error",
                "error": "libredwg_dxf_failed",
                "input": input_path, "run_dir": run_dir,
                "sidecar_process": True,
                "tool_paths": {k: v for k, v in tools.items() if k != "search_dirs"},
                "commands": commands,
                "json_output": json_out,
                "json_exists": os.path.exists(json_out)}

    return {"route": route, "status": "ok",
            "input": input_path,
            "run_dir": run_dir,
            "sidecar_process": True,
            "license_boundary": "GPL LibreDWG invoked as a separate CLI process; no import/link.",
            "tool_paths": {k: v for k, v in tools.items() if k != "search_dirs"},
            "commands": commands,
            "json_output": json_out,
            "json_exists": os.path.exists(json_out),
            "dxf_output": dxf_out,
            "dxf_exists": os.path.exists(dxf_out)}


# --- per-route implementations -------------------------------------------------

def r_dxf_fast_secondary(args):
    route = "dxf_fast_secondary"
    need_input(args.input, route)
    try:
        import ezdxf
        import logging
        from shapely.geometry import LineString, Point  # noqa: F401
    except Exception as e:
        unavailable(route, "ezdxf/shapely", type(e).__name__)
    logging.getLogger("ezdxf").setLevel(logging.ERROR)
    doc = ezdxf.readfile(args.input)
    msp = doc.modelspace()
    by_type = {}
    total_len = 0.0
    for e in msp:
        t = e.dxftype()
        by_type[t] = by_type.get(t, 0) + 1
        if t == "LINE":
            s, en = e.dxf.start, e.dxf.end
            total_len += LineString([(s.x, s.y), (en.x, en.y)]).length
    layers = sorted({e.dxf.layer for e in msp if e.dxf.hasattr("layer")})
    virtual_by_type = {}
    virtual_layers = {}
    virtual_errors = 0

    def virtual_leaf_entities(entity, depth=0):
        nonlocal virtual_errors
        if depth > 24:
            virtual_errors += 1
            return
        if entity.dxftype() == "INSERT":
            try:
                for child in entity.virtual_entities():
                    yield from virtual_leaf_entities(child, depth + 1)
            except Exception:
                virtual_errors += 1
        else:
            yield entity

    for entity in msp:
        for leaf in virtual_leaf_entities(entity):
            t = leaf.dxftype()
            virtual_by_type[t] = virtual_by_type.get(t, 0) + 1
            layer = leaf.dxf.layer if leaf.dxf.hasattr("layer") else ""
            virtual_layers[layer] = virtual_layers.get(layer, 0) + 1
    emit({"route": route, "status": "ok", "input": args.input,
          "dxf_version": doc.dxfversion,
          "entity_count": sum(by_type.values()),
          "entities_by_type": by_type,
          "line_total_length": round(total_len, 6),
          "layer_count": len(layers), "layers": layers[:50],
          "virtual_entity_count": sum(virtual_by_type.values()),
          "virtual_entities_by_type": virtual_by_type,
          "virtual_layer_count": len(virtual_layers),
          "virtual_layers": dict(sorted(virtual_layers.items())[:100]),
          "virtual_errors": virtual_errors})


def r_ifc_bim_semantic(args):
    route = "ifc_bim_semantic"
    need_input(args.input, route)
    try:
        import ifcopenshell
    except Exception as e:
        unavailable(route, "ifcopenshell", type(e).__name__)
    f = ifcopenshell.open(args.input)
    counts = {}
    for cls in ("IfcWall", "IfcSlab", "IfcSpace", "IfcBuildingStorey",
                "IfcDoor", "IfcWindow", "IfcColumn", "IfcBeam"):
        try:
            counts[cls] = len(f.by_type(cls))
        except Exception:
            counts[cls] = 0
    emit({"route": route, "status": "ok", "input": args.input,
          "schema": f.schema, "total_entities": len(f.by_type("IfcRoot")),
          "element_counts": counts})


def r_solid_brep_occ(args):
    route = "solid_brep_occ"
    need_input(args.input, route)
    try:
        import cadquery as cq
    except Exception as e:
        unavailable(route, "cadquery/OCP", type(e).__name__)
    ext = os.path.splitext(args.input)[1].lower()
    if ext in (".step", ".stp"):
        shp = cq.importers.importStep(args.input)
    elif ext in (".brep",):
        from OCP.BRepTools import BRepTools
        from OCP.BRep import BRep_Builder
        from OCP.TopoDS import TopoDS_Shape
        s = TopoDS_Shape()
        BRepTools.Read_s(s, args.input, BRep_Builder())
        shp = cq.Workplane().add(cq.Shape(s))
    else:
        emit({"route": route, "status": "error", "error": "unsupported_ext",
              "detail": f"{ext}; supported: .step/.stp/.brep"}, 5)
    solids = shp.solids().vals()
    faces = shp.faces().vals()
    edges = shp.edges().vals()
    vol = sum(s.Volume() for s in solids) if solids else 0.0
    bb = shp.val().BoundingBox()
    emit({"route": route, "status": "ok", "input": args.input,
          "solid_count": len(solids), "face_count": len(faces),
          "edge_count": len(edges), "total_volume": round(vol, 6),
          "bbox": {"xlen": round(bb.xlen, 4), "ylen": round(bb.ylen, 4),
                   "zlen": round(bb.zlen, 4)}})


def r_parametric_rebuild(args):
    route = "parametric_rebuild"
    if not args.out:
        emit({"route": route, "status": "error", "error": "out_required",
              "detail": "parametric_rebuild needs --out <file.step|.stl|.svg>"}, 4)
    try:
        import cadquery as cq
    except Exception as e:
        unavailable(route, "cadquery/OCP", type(e).__name__)
    # Demonstrator parametric solid (real geometry generation, not a stub).
    L = args.p_len if args.p_len else 20.0
    W = args.p_wid if args.p_wid else 10.0
    H = args.p_hgt if args.p_hgt else 5.0
    model = cq.Workplane("XY").box(L, W, H).edges("|Z").fillet(1.0)
    os.makedirs(os.path.dirname(os.path.abspath(args.out)) or ".", exist_ok=True)
    ext = os.path.splitext(args.out)[1].lower()
    if ext in (".step", ".stp"):
        cq.exporters.export(model, args.out)
        fmt = "STEP"
    elif ext == ".stl":
        cq.exporters.export(model, args.out)
        fmt = "STL"
    elif ext == ".svg":
        cq.exporters.export(model, args.out)
        fmt = "SVG"
    else:
        emit({"route": route, "status": "error", "error": "unsupported_out_ext",
              "detail": f"{ext}; supported: .step/.stp/.stl/.svg"}, 5)
    vol = model.val().Volume()
    emit({"route": route, "status": "ok", "out": args.out, "format": fmt,
          "params": {"len": L, "wid": W, "hgt": H, "fillet": 1.0},
          "generated_volume": round(vol, 6),
          "out_bytes": os.path.getsize(args.out)})


def r_mesh_analysis(args):
    route = "mesh_analysis"
    need_input(args.input, route)
    try:
        import trimesh
    except Exception as e:
        unavailable(route, "trimesh", type(e).__name__)
    m = trimesh.load(args.input, force="mesh")
    if m.is_empty:
        raise ValueError("trimesh read no faces")
    emit({"route": route, "status": "ok", "input": args.input,
          "vertices": int(len(m.vertices)), "faces": int(len(m.faces)),
          "is_watertight": bool(m.is_watertight),
          "volume": round(float(m.volume), 6) if m.is_watertight else None,
          "area": round(float(m.area), 6),
          "bounds": m.bounds.tolist(), "euler_number": int(m.euler_number)})


def r_pointcloud_route(args):
    route = "pointcloud_route"
    need_input(args.input, route)
    ext = os.path.splitext(args.input)[1].lower()
    if ext in (".las", ".laz"):
        try:
            import laspy
        except Exception as e:
            unavailable(route, "laspy", type(e).__name__)
        las = laspy.read(args.input)
        emit({"route": route, "status": "ok", "input": args.input,
              "reader": "laspy", "point_count": int(las.header.point_count),
              "point_format": int(las.header.point_format.id),
              "scales": list(las.header.scales),
              "mins": list(las.header.mins), "maxs": list(las.header.maxs)})
    else:
        try:
            import open3d as o3d
        except Exception as e:
            unavailable(route, "open3d", type(e).__name__)
        pcd = o3d.io.read_point_cloud(args.input)
        n = len(pcd.points)
        if n == 0:
            raise ValueError("open3d read no points")
        bb = pcd.get_axis_aligned_bounding_box()
        emit({"route": route, "status": "ok", "input": args.input,
              "reader": "open3d", "point_count": int(n),
              "bbox_min": list(bb.min_bound), "bbox_max": list(bb.max_bound)})


def r_geo_vector_route(args):
    route = "geo_vector_route"
    need_input(args.input, route)
    try:
        import pyproj  # noqa: F401
    except Exception as e:
        unavailable(route, "pyproj", type(e).__name__)
    info = {}
    try:
        from osgeo import ogr
        ds = ogr.Open(args.input)
        lyr = ds.GetLayer(0)
        info["reader"] = "osgeo.ogr"
        info["feature_count"] = lyr.GetFeatureCount()
        srs = lyr.GetSpatialRef()
        info["crs"] = srs.ExportToWkt()[:120] if srs else None
    except Exception:
        try:
            import pyogrio
        except Exception as e:
            unavailable(route, "gdal/pyogrio", type(e).__name__)
        meta = pyogrio.read_info(args.input)
        info["reader"] = "pyogrio"
        info["feature_count"] = int(meta.get("features", -1))
        info["fields"] = list(meta.get("fields", []))[:30]
        info["crs"] = str(meta.get("crs"))
        info["geometry_type"] = str(meta.get("geometry_type"))
    emit({"route": route, "status": "ok", "input": args.input, **info})


def r_pdf_svg_vector_route(args):
    route = "pdf_svg_vector_route"
    need_input(args.input, route)
    ext = os.path.splitext(args.input)[1].lower()
    if ext == ".svg":
        try:
            from svgpathtools import svg2paths2
        except Exception as e:
            unavailable(route, "svgpathtools", type(e).__name__)
        paths, attrs, svg_attr = svg2paths2(args.input)
        total = sum(p.length() for p in paths)
        seg = sum(len(p) for p in paths)
        emit({"route": route, "status": "ok", "input": args.input,
              "reader": "svgpathtools", "path_count": len(paths),
              "segment_count": seg, "total_path_length": round(total, 4)})
    elif ext == ".pdf":
        try:
            import fitz
        except Exception as e:
            unavailable(route, "pymupdf(fitz)", type(e).__name__)
        doc = fitz.open(args.input)
        page = doc[0]
        draws = page.get_drawings()
        emit({"route": route, "status": "ok", "input": args.input,
              "reader": "pymupdf", "page_count": doc.page_count,
              "page0_vector_drawings": len(draws),
              "page0_size": [round(page.rect.width, 2),
                             round(page.rect.height, 2)]})
    else:
        emit({"route": route, "status": "error", "error": "unsupported_ext",
              "detail": f"{ext}; supported: .svg/.pdf"}, 5)


def r_raster_compare_route(args):
    route = "raster_compare_route"
    need_input(args.input, route)
    if args.input2:
        need_input(args.input2, route)
    out = compare_raster_images(args.input, args.input2)
    out["route"] = route
    if out["status"] == "ok" and "ssim" not in out:
        if args.input2:
            out["status"] = "error"
            out["error"] = out.get("compare_status", "not_compared")
        else:
            out["compare_status"] = "no_second_image"
    emit(out, {"ok": 0, "unavailable": 3}.get(out["status"], 5))


def compare_raster_images(input_path, input2_path=None):
    try:
        import cv2
    except Exception as e:
        return {"status": "unavailable", "error": "opencv_unavailable", "detail": type(e).__name__}
    img = cv2.imread(input_path, cv2.IMREAD_GRAYSCALE)
    if img is None:
        return {"status": "error", "error": "image_unreadable", "detail": input_path}
    out = {
        "status": "ok",
        "input": input_path,
        "reader": "opencv",
        "shape": list(img.shape),
        "mean_intensity": round(float(img.mean()), 4),
    }
    if input2_path and os.path.exists(input2_path):
        img2 = cv2.imread(input2_path, cv2.IMREAD_GRAYSCALE)
        if img2 is None:
            out["compare_status"] = "image_unreadable"
        elif img2.shape != img.shape:
            out["compare_status"] = "shape_mismatch"
            out["compare_shape"] = list(img2.shape)
        else:
            try:
                from skimage.metrics import structural_similarity as ssim
                out["compare_to"] = input2_path
                out["ssim"] = round(float(ssim(img, img2)), 6)
            except Exception as e:
                out["compare_note"] = f"skimage ssim unavailable: {type(e).__name__}"
    return out


ROUTES = {
    "dxf_fast_secondary": (r_dxf_fast_secondary, ["ezdxf", "shapely"], []),
    "ifc_bim_semantic": (r_ifc_bim_semantic, ["ifcopenshell"], []),
    "solid_brep_occ": (r_solid_brep_occ, ["OCP", "cadquery"], []),
    "parametric_rebuild": (r_parametric_rebuild, ["cadquery", "OCP"], []),
    "mesh_analysis": (r_mesh_analysis, ["trimesh", "meshio"], ["open3d"]),
    "pointcloud_route": (r_pointcloud_route, ["open3d", "laspy"], []),
    "geo_vector_route": (r_geo_vector_route, [("osgeo", "pyogrio"), "pyproj"], []),
    "pdf_svg_vector_route": (r_pdf_svg_vector_route, ["svgpathtools", "svgelements"], ["fitz"]),
    "raster_compare_route": (r_raster_compare_route, ["cv2", "skimage"], []),
}


def probe():
    needs = [need for _, required, optional in ROUTES.values() for need in required + optional]
    names = sorted({name for need in needs for name in ([need] if isinstance(need, str) else need)})
    owners = metadata.packages_distributions()
    with ThreadPoolExecutor(PROBES_AT_ONCE) as pool:
        found = {r["import"]: r for r in pool.map(lambda name: probe_module(name, owners.get(name)), names)}

    def chosen(need):
        if isinstance(need, str):
            return found[need]
        return next((found[name] for name in need if found[name]["importable"]), found[need[-1]])

    routes = {}
    for route, (_, required, optional) in ROUTES.items():
        records = [chosen(need) for need in required]
        routes[route] = {"available": all(r["importable"] for r in records),
                         "required": records, "optional": [chosen(need) for need in optional]}
    emit({"routes": routes, "folders": [f for f in sys.path[1:] if os.path.isdir(f)]})


def probe_module(name, owners):
    try:
        done = subprocess.run([sys.executable, "-c", "import importlib, sys; importlib.import_module(sys.argv[1])", name],
                              capture_output=True, timeout=90)
        note = None if done.returncode == 0 else "import_error" if done.returncode == 1 else f"child_exit_{done.returncode}"
    except subprocess.TimeoutExpired:
        note = "timeout"
    dist = owners[0] if owners else None
    return {"import": name, "dist": dist, "importable": note is None,
            "version": metadata.version(dist) if dist else None, "note": note, "kind": "module"}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--probe", action="store_true", help="import every library in its own process and report")
    ap.add_argument("--route")
    ap.add_argument("--input", default=None)
    ap.add_argument("--input2", default=None, help="second image for compare")
    ap.add_argument("--out", default=None, help="output path (parametric_rebuild)")
    ap.add_argument("--p-len", dest="p_len", type=float, default=None)
    ap.add_argument("--p-wid", dest="p_wid", type=float, default=None)
    ap.add_argument("--p-hgt", dest="p_hgt", type=float, default=None)
    args = ap.parse_args()
    if args.probe:
        probe()
    if args.route not in ROUTES:
        emit({"route": args.route, "status": "error",
              "error": "route_not_python_runnable",
              "detail": "known routes: " + ", ".join(ROUTES)}, 2)
    keep_stdout_for_the_answer()
    try:
        ROUTES[args.route][0](args)
    except Exception as e:
        emit({"route": args.route, "status": "error", "error": "route_failed",
              "detail": f"{type(e).__name__}: {e}"}, 5)


if __name__ == "__main__":
    main()
