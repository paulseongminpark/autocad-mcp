class Writes:
    def run_operation(self, op_id, args=None, write_mode=None, dwg_path=None, out_dir=None):
        return self._call("run", op_id=op_id, args=args, write_mode=write_mode, dwg=dwg_path, out=out_dir)

    def run_command_template(self, template_id, slots, dwg=None, *, timeout_sec=None):
        return self._call("template", timeout_sec, template_id=template_id, slots=slots, dwg=dwg)

    def patch_dry_run(self, patch):
        return self._call("patch dry-run", patch=patch)

    def patch_apply_staged(self, patch, dwg_path, out_dir):
        return self._call("patch apply-staged", patch=patch, dwg_path=dwg_path, out_dir=out_dir)

    def anchor_set(self, dwg_path, handle, body, out_dir, *, author_agent, tags=None):
        return self._call("anchor set", dwg=dwg_path, handle=str(handle), body=body,
                          author_agent=author_agent, tags=tags, out=out_dir)

    def anchor_clear(self, dwg_path, handle, out_dir, *, author_agent):
        return self._call("anchor clear", dwg=dwg_path, handle=str(handle), author_agent=author_agent, out=out_dir)

    def anchor_get(self, ir_path, handle):
        return self._call("anchor get", ir=ir_path, handle=str(handle))

    def anchor_list(self, ir_path):
        return self._call("anchor list", ir=ir_path)
