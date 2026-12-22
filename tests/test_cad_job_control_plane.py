import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
JOB_SCHEMA = ROOT / "schemas" / "cad_job.schema.json"


def test_cad_job_schema_documents_supported_operations_and_safety_modes():
    schema = json.loads(JOB_SCHEMA.read_text(encoding="utf-8"))

    assert schema["title"] == "Ariadne AutoCAD SDK Job"
    props = schema["properties"]
    assert props["operation"]["enum"] == [
        "inspect.database.summary",
        "write.layer.create",
        "write.entity.line",
        "write.entity.circle",
        "inspect.entity.count",
        "write.xrecord.set",
        "inspect.xrecord.get",
        "write.xdata.set",
        "inspect.xdata.get",
        "write.block.simple_create",
        "write.block.insert",
        "inspect.block.count",
        "write.layout.create",
        "inspect.layout.list",
        "inspect.xref.list",
        "inspect.runtime.capabilities",
        "live.reactor.enable",
        "inspect.reactor.registry",
        "live.reactor.disable",
        "inspect.overrule.registry",
        "live.overrule.enable",
        "live.overrule.disable",
        "inspect.jig.host_support",
        "live.jig.point_probe",
        "extend.customclass.create",
        "inspect.customclass.count",
        "extend.customobject.create",
        "inspect.customobject.count",
        "inspect.protocol.queryx",
    ]
    assert "write_original" in props["write_mode"]["enum"]
    assert "live_edit" in props["write_mode"]["enum"]
    assert schema["required"] == ["operation"]

    customclass_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "extend.customclass.create"
    )
    class_args = customclass_rule["then"]["properties"]["args"]
    assert class_args["required"] == ["center", "size"]
    assert class_args["properties"]["center"]["$ref"] == "#/$defs/point"

    customobject_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "extend.customobject.create"
    )
    object_args = customobject_rule["then"]["properties"]["args"]
    assert object_args["required"] == ["key", "value"]
    assert object_args["properties"]["key"]["minLength"] == 1

    xrecord_get_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "inspect.xrecord.get"
    )
    assert xrecord_get_rule["then"]["properties"]["args"]["required"] == ["key"]

    circle_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "write.entity.circle"
    )
    circle_args = circle_rule["then"]["properties"]["args"]
    assert circle_args["required"] == ["center", "radius"]
    assert circle_args["properties"]["center"]["$ref"] == "#/$defs/point"
    assert circle_args["properties"]["radius"]["exclusiveMinimum"] == 0

    entity_count_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "inspect.entity.count"
    )
    assert entity_count_rule["then"]["properties"]["args"]["properties"]["type"]["type"] == "string"

    xdata_set_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "write.xdata.set"
    )
    xdata_args = xdata_set_rule["then"]["properties"]["args"]
    assert xdata_args["required"] == ["app", "value"]
    assert xdata_args["properties"]["app"]["minLength"] == 1

    xdata_get_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "inspect.xdata.get"
    )
    assert xdata_get_rule["then"]["properties"]["args"]["required"] == ["app"]

    point_probe_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "live.jig.point_probe"
    )
    assert point_probe_rule["then"]["properties"]["args"]["required"] == ["point"]
    assert point_probe_rule["then"]["properties"]["args"]["properties"]["point"]["$ref"] == "#/$defs/point"

    block_create_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "write.block.simple_create"
    )
    block_args = block_create_rule["then"]["properties"]["args"]
    assert block_args["required"] == ["name"]
    assert block_args["properties"]["name"]["minLength"] == 1

    block_insert_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "write.block.insert"
    )
    insert_args = block_insert_rule["then"]["properties"]["args"]
    assert insert_args["required"] == ["name", "position"]
    assert insert_args["properties"]["position"]["$ref"] == "#/$defs/point"

    layout_create_rule = next(
        rule for rule in schema["allOf"]
        if rule["if"]["properties"]["operation"]["const"] == "write.layout.create"
    )
    assert layout_create_rule["then"]["properties"]["args"]["required"] == ["name"]
