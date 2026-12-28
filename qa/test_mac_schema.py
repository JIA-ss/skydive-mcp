"""Verify macos.schema.TOOLS parity with src/Server.cs and structural invariants."""
import json
from pathlib import Path
import re
import unittest

from macos.schema import (
    CONTROL_STATES,
    DETAIL_LIMIT,
    GOAL_LIMIT,
    INT32_MAX,
    MAX_CHANGES,
    STEP_FIELDS,
    TOOLS,
)

SERVER_CS = Path(__file__).resolve().parents[1] / "src" / "Server.cs"
WORKFLOW_CS = Path(__file__).resolve().parents[1] / "src" / "Workflow.cs"
LIVE_SESSION_CS = Path(__file__).resolve().parents[1] / "src" / "LiveSession.cs"


def parse_server_tools():
    text = SERVER_CS.read_text(encoding="utf-8")
    # Match Tool("name", ..., "required", readBool) entries in Schema.Make().
    pattern = re.compile(r'Tool\("(skydive_[a-z_]+)",')
    names = pattern.findall(text)
    annotations = {}
    allowed = {}
    for line in text.splitlines():
        m = re.search(r'case "(skydive_[a-z_]+)":(.*?);break;', line)
        if m:
            keys = re.findall(r'"([a-z0-9_]+)"', m.group(2))
            if "new string[0]" in m.group(2):
                allowed[m.group(1)] = set()
            else:
                allowed[m.group(1)] = set(keys)
    # Handle grouped case for skydive_end_task and skydive_stop
    if re.search(r'case "skydive_end_task":case "skydive_stop":\s*allowed=new string\[0\]', text):
        allowed["skydive_end_task"] = set()
        allowed["skydive_stop"] = set()
    # Extract required string and read flag for each Tool call
    req_matches = re.findall(
        r'Tool\("(skydive_[a-z_]+)".*?"([a-z_,]*)",(true|false)\)',
        text,
        re.S,
    )
    for name, req, read in req_matches:
        annotations[name] = (set(req.split(",")) if req else set(), read == "true")
    return names, allowed, annotations


class MacSchemaTests(unittest.TestCase):
    def test_exact_14_tools_and_order(self):
        names, allowed, meta = parse_server_tools()
        self.assertEqual(len(names), 14)
        self.assertEqual([t["name"] for t in TOOLS], names)
        for tool in TOOLS:
            name = tool["name"]
            schema = tool["inputSchema"]
            self.assertEqual(schema["type"], "object")
            self.assertIs(schema["additionalProperties"], False)
            # Only Windows can stop a stranded native question by its receipt.
            if name == "skydive_stop":
                self.assertEqual(allowed[name], {"job_id"})
                self.assertEqual(schema["properties"], {})
            else:
                self.assertEqual(set(schema["properties"].keys()), allowed[name], name)
            expected_req, read = meta[name]
            self.assertEqual(set(schema["required"]), expected_req, name)
            self.assertEqual(
                tool["annotations"],
                {
                    "readOnlyHint": read,
                    "destructiveHint": not read,
                    "idempotentHint": read,
                    "openWorldHint": not read,
                },
                name,
            )

    def test_constants_match_csharp_sources(self):
        wf = WORKFLOW_CS.read_text(encoding="utf-8")
        ls = LIVE_SESSION_CS.read_text(encoding="utf-8")
        self.assertIn(f"GoalLimit={GOAL_LIMIT}", wf)
        self.assertIn(f"DetailLimit={DETAIL_LIMIT}", wf)
        self.assertIn(f"MaxChanges={MAX_CHANGES}", ls)
        states_match = re.search(r"ControlStates=\{([^}]+)\}", wf)
        self.assertIsNotNone(states_match)
        cs_states = re.findall(r'"([^"]+)"', states_match.group(1))
        self.assertEqual(CONTROL_STATES, cs_states)

        server = SERVER_CS.read_text(encoding="utf-8")
        step_match = re.search(r"StepFields=\{([^}]+)\}", server)
        self.assertIsNotNone(step_match)
        cs_step_fields = re.findall(r'"([^"]+)"', step_match.group(1))
        self.assertEqual(STEP_FIELDS, cs_step_fields)

    def test_nested_constraints_and_json_serializable(self):
        encoded = json.dumps(TOOLS, ensure_ascii=False)
        parsed = json.loads(encoded)
        self.assertEqual(len(parsed), 14)

        by_name = {t["name"]: t["inputSchema"]["properties"] for t in TOOLS}
        step_item = by_name["skydive_chain"]["steps"]["items"]
        self.assertIs(step_item["additionalProperties"], False)
        self.assertEqual(set(step_item["properties"].keys()), set(STEP_FIELDS))
        self.assertEqual(step_item["required"], ["window_title", "target_pid", "instruction"])
        self.assertEqual(by_name["skydive_chain"]["steps"]["minItems"], 2)
        self.assertEqual(by_name["skydive_chain"]["steps"]["maxItems"], 4)

        self.assertEqual(by_name["skydive_steer"]["revision"]["maximum"], MAX_CHANGES - 1)
        self.assertEqual(by_name["skydive_result"]["after_progress"]["maximum"], INT32_MAX)
        self.assertEqual(by_name["skydive_self_test"]["timeout_sec"]["minimum"], 10)
        self.assertEqual(by_name["skydive_self_test"]["timeout_sec"]["maximum"], 90)
        self.assertEqual(by_name["skydive_send"]["timeout_sec"]["maximum"], 120)
        self.assertEqual(by_name["skydive_send"]["wait_ms"]["maximum"], 45000)
        self.assertEqual(by_name["skydive_send"]["expected_control"]["properties"]["state"]["enum"], CONTROL_STATES)

    def test_descriptions_avoid_windows_specific_claims(self):
        def walk_descriptions(obj):
            if isinstance(obj, dict):
                if "description" in obj:
                    yield obj["description"]
                for value in obj.values():
                    yield from walk_descriptions(value)
            elif isinstance(obj, list):
                for item in obj:
                    yield from walk_descriptions(item)

        descriptions = list(walk_descriptions(TOOLS))
        self.assertTrue(descriptions)
        for text in descriptions:
            self.assertNotIn("Windows", text)
            self.assertNotIn("UAC", text)


if __name__ == "__main__":
    unittest.main()
