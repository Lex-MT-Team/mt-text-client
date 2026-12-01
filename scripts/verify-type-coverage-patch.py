#!/usr/bin/env python3
"""Verifier for the VA/VG/AV/AG type-coverage patch.

Static checks (regex / brace-matched method bodies, no build needed), by label:
  layering.*       AlgoTypeNames lives in Core; Core has no dependency on Commands.
  catalog.*        VA/VE -> "Vector", VG/AV/AG/BA/BG exact names, DG/DSG -> "Depth Shots Group".
  create.*         CreateAlgo: core name = Resolve(signature), else an exact core type
                   name, else unknown_signature before SAVE; the label goes to
                   description + existing info; mt-algo- names are reserved.
  display.*        One resolver (info -> description -> legacy name, any mt-algo- value
                   hidden) shared by list view, duplicate detection and rename; the
                   list fallback is the canonical type, then "(unlabeled)", never mt-algo-.
  rename.*         Rename uses the shared label writer and re-canonicalises name.
  select.*         D3: signature_required for single+group types, signature_invalid
                   for a signature of another type, checked before any scan.
  bundled.*        D6: bundled templates with missing/placeholder/mismatched
                   signature or name are never used; no "Template" default.
  mcp_new_name.*   Shared sanitizer keeps spaces, strips other punctuation, quotes.
  mcp_args.*       Unknown mt_algos_create arguments rejected; accepted list == schema.
  mcp_selectors.*  Flag-shaped new_name, whitespace/non-code preset_name and
                   non-positive source_algo_id rejected at the gateway; handler
                   refuses flag-shaped flag values. Gateway and handler share
                   one predicate (AlgoTypeNames.IsFlagShaped: leading '-' or "--").
  scanner.*        Scanner classification keyed on signature {SG, VG, AG, BG, DG, DSG}.
  tests.*          The named regression, handler-level, gateway and parser tests exist.

dotnet (REQUIRED by default): `dotnet build -c Release` plus the targeted
tests. An absent dotnet, a failed build or a failed test fails the verifier.
  --allow-missing-dotnet   explicit opt-out: only an ABSENT dotnet is tolerated
                           (reported SKIP); a present dotnet must still pass.
  --require-dotnet         accepted for compatibility; this is the default.
Exit 0 only if every static assertion and the dotnet steps pass.
"""
import os
import re
import shutil
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
ALGOS = "Commands/AlgosCommand.cs"
PREREQ = "Core/AlgoPrerequisites.cs"
MCP = "MCP/McpServer.cs"
REGISTRY = "Core/ToolRegistry.cs"
T_NAMES = "tests/MTTextClient.Tests/Unit/AlgoTypeNamesTests.cs"
T_PREREQ = "tests/MTTextClient.Tests/Unit/AlgoPrerequisitesUnitTests.cs"
T_HANDLER = "tests/MTTextClient.Tests/Unit/AlgosCommandTypeCoverageUnitTests.cs"
T_MCP = "tests/MTTextClient.Tests/Static/AlgosCreateUnknownArgumentRuntimeTests.cs"
TEST_PROJ = "tests/MTTextClient.Tests/MTTextClient.Tests.csproj"
T_GATEWAY = "tests/MTTextClient.Tests/Unit/AlgosCreateMcpGatewayUnitTests.cs"
TEST_FILTER = "|".join("FullyQualifiedName~" + c for c in (
    "AlgoTypeNamesTests", "AlgoPrerequisitesUnitTests",
    "AlgosCommandTypeCoverageUnitTests", "AlgosCreateUnknownArgumentRuntimeTests",
    "AlgosCreateMcpGatewayUnitTests"))

results = []


def read(rel):
    path = os.path.join(ROOT, rel)
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8") as f:
        return f.read()


def body(src, header_regex):
    """Return the brace-delimited body following the first match of header_regex."""
    m = re.search(header_regex, src)
    if not m:
        return ""
    i = src.find("{", m.end())
    if i < 0:
        return ""
    depth = 0
    for j in range(i, len(src)):
        c = src[j]
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return src[i:j + 1]
    return ""


def code_only(src):
    """Strip // line comments so prose in comments cannot satisfy/break checks."""
    return re.sub(r"//[^\n]*", "", src)


def check(name, ok, detail=""):
    results.append((name, bool(ok)))
    print(f"{'PASS' if ok else 'FAIL'}  {name}" + (f"  -- {detail}" if detail and not ok else ""))


def has_test(src, name):
    return re.search(rf"\b(void|Task)\s+{name}\s*\(", src) is not None


algos = read(ALGOS)
prereq = read(PREREQ)
mcp = read(MCP)
registry = read(REGISTRY)
t_names, t_prereq, t_handler, t_mcp = read(T_NAMES), read(T_PREREQ), read(T_HANDLER), read(T_MCP)
t_gateway = read(T_GATEWAY)

# ── 6. layering (checked first: later checks read the catalog from Core) ──
check("layering.AlgoTypeNames_defined_in_Core", re.search(r"public\s+static\s+class\s+AlgoTypeNames\b", prereq))
check("layering.AlgoTypeNames_not_defined_in_Commands", not re.search(r"class\s+AlgoTypeNames\b", algos))
check("layering.Core_has_no_Commands_dependency", "MTTextClient.Commands" not in code_only(prereq))
catalog = body(prereq, r"public\s+static\s+class\s+AlgoTypeNames\b")

# ── 1. SignatureToName ────────────────────────────────────────────────
s2n = body(catalog, r"SignatureToName\s*=\s*new\([^)]*\)")
pairs = dict(re.findall(r'\["(\w+)"\]\s*=\s*"([^"]+)"', s2n))
check("catalog.VA_maps_to_Vector", pairs.get("VA") == "Vector", f"VA -> {pairs.get('VA')!r}")
check("catalog.legacy_VE_maps_to_Vector", pairs.get("VE") == "Vector", f"VE -> {pairs.get('VE')!r}")
expected_core = {"VG": "Vector Group", "AV": "Averages", "AG": "Averages Group",
                 "BA": "Shot Detect", "BG": "Shot Detect Group",
                 "DG": "Depth Shots Group", "DSG": "Depth Shots Group"}
check("catalog.VG_AV_AG_BA_BG_DG_DSG_exact_core_names",
      all(pairs.get(k) == v for k, v in expected_core.items()),
      str({k: pairs.get(k) for k in expected_core}))

# ── 2. CreateAlgo name / description / duplicates; rename ─────────────
create = code_only(body(algos, r"private\s+CommandResult\s+CreateAlgo\s*\("))
check("create.CreateAlgo_found", bool(create))
# D6: canonical name from the signature only; any unknown/empty signature
# must be refused before SAVE.
check("create.source_signature_must_resolve",
      re.search(r"coreTypeName\s*=\s*AlgoTypeNames\.Resolve\(\s*source\.signature\s*\)\s*;", create)
      and re.search(r"\bfresh\.name\s*=\s*coreTypeName\s*;", create))
check("create.unknown_signature_fails_before_save",
      re.search(r"if\s*\(\s*coreTypeName\s*==\s*null\s*\)\s*return\s+CommandResult\.Fail\(\s*\$\"source_signature_unknown", create)
      and create.find("source_signature_unknown") < create.find("AlgoActionType.SAVE"))
check("create.no_name_eq_finalName_or_raw_source_name",
      not re.search(r"\bfresh\.name\s*=\s*(finalName|source\.name)\s*;", create))
check("create.label_written_to_description_and_info", "SetDisplayLabel(fresh, finalName)" in create)
set_label = code_only(body(algos, r"private\s+static\s+void\s+SetDisplayLabel\s*\("))
check("create.set_label_updates_description_and_existing_info_only",
      re.search(r"algo\.description\s*=\s*label\s*;", set_label)
      and re.search(r"if\s*\(\s*infoKey\s*!=\s*null\s*\)\s*AlgorithmStore\.UpdateParameter\(\s*algo\s*,\s*infoKey\s*,\s*label\s*\)", set_label))
check("create.duplicate_check_uses_shared_display_name_resolver",
      re.search(r"duplicate\s*=\s*AlgoTypeNames\.FindByDisplayName\([^;]*finalName\s*\)\s*;", create)
      and not re.search(r"existing\.(name|description)", create))
check("create.create_rejects_label_key_names", "IsReservedDisplayName(newName)" in create)
display = code_only(body(catalog, r"public\s+static\s+string\?\s+DisplayNameOf\s*\("))
check("display.resolver_order_info_description_name",
      0 <= display.find("InfoOf(algo)") < display.find("algo.description") < display.find("algo.name"))
# IsHiddenLabel is expression-bodied: read it up to its ';'.
hidden_fn = re.search(r"public\s+static\s+bool\s+IsHiddenLabel\s*\([^)]*\)\s*=>([^;]*);", catalog)
check("display.resolver_hides_any_mt_algo_value",
      bool(hidden_fn) and 'StartsWith("mt-algo-"' in hidden_fn.group(1)
      and all(re.search(rf"!\s*IsHiddenLabel\(\s*{v}\s*\)", display) for v in ("info", "description"))
      and re.search(r"IsHiddenLabel\(\s*name\s*\)", display) is not None)
list_resolver = re.search(r"private\s+static\s+string\s+ResolveDisplayName\s*\(AlgorithmData algo\)\s*(?://[^\n]*\n\s*)*=>([^;]*);", algos)
check("display.list_view_uses_the_same_resolver",
      list_resolver and "AlgoTypeNames.DisplayNameOf(algo)" in list_resolver.group(1))
check("create.reserved_names_are_mt_algo_core_or_flag_shaped",
      re.search(r"IsReservedDisplayName\(string name\)\s*=>[\s\S]{0,200}IsHiddenLabel\(name\)", algos)
      and "IsCoreTypeName" in algos and "IsFlagShaped" in algos)
check("display.resolver_legacy_name_unless_canonical",
      "Resolve(algo.signature)" in display and re.search(r"isCanonical\s*\?\s*null\s*:\s*name", display))
check("display.localization_key_pattern_is_mt_algo_lbl", '"^mt-algo-.*-lbl$"' in catalog)
find = code_only(body(catalog, r"public\s+static\s+AlgorithmData\?\s+FindByDisplayName\s*\("))
check("display.duplicate_compare_is_case_insensitive",
      "DisplayNameOf(algo)" in find and "OrdinalIgnoreCase" in find)
rename = code_only(body(algos, r"private\s+CommandResult\s+RenameAlgo\s*\("))
check("rename.uses_shared_resolver", "AlgoTypeNames.DisplayNameOf(algo)" in rename)
check("rename.request_built_by_shared_label_writer", "BuildRenameRequest(algo, newName)" in rename)
rename_req = code_only(body(algos, r"public\s+static\s+AlgorithmData\s+BuildRenameRequest\s*\("))
check("rename.request_sets_label_and_recanonicalises_name",
      "SetDisplayLabel(request, newName)" in rename_req
      and re.search(r"request\.name\s*=\s*typeName", rename_req))

# ── 3. new_name sanitizer allows spaces ───────────────────────────────
build_create = body(mcp, r"private\s+static\s+string\s+BuildAlgosCreateCommand\s*\(")
check("mcp_new_name.BuildAlgosCreateCommand_found", bool(build_create))
# The sanitizer is shared by the gateway validator and the builder.
clean_fn = body(mcp, r"public\s+static\s+string\s+CleanAlgoNewName\s*\(")
check("mcp_new_name.builder_uses_shared_sanitizer", "CleanAlgoNewName(newName)" in code_only(build_create))
san = re.search(r"raw\.Where\(\s*c\s*=>(.*?)\)\.ToArray\(\)", clean_fn)
san_txt = san.group(1) if san else ""
check("mcp_new_name.sanitizer_allows_space", "c == ' '" in san_txt, san_txt)
check("mcp_new_name.sanitizer_keeps_rest",
      all(tok in san_txt for tok in ("char.IsLetterOrDigit(c)", "c == '-'", "c == '_'", "c == '.'"))
      and "IsPunctuation" not in san_txt and "IsWhiteSpace" not in san_txt, san_txt)
check("mcp_new_name.spaced_name_is_quoted_for_repl_parser",
      re.search(r"--new-name \\\"\{cleanName\}\\\"", build_create))

# ── 4/5(scanner). classification keyed on signature ──────────────────
pred = body(catalog, r"ScannerSignatures\s*=\s*\n?\s*new\([^)]*\)")
scanner_set = set(re.findall(r'"(\w+)"', pred))
check("scanner.scanner_set_is_SG_VG_AG_BG_DG_DSG", scanner_set == {"SG", "VG", "AG", "BG", "DG", "DSG"},
      str(sorted(scanner_set)))
check("scanner.singles_not_in_scanner_set", not scanner_set & {"SA", "VA", "AV", "BA", "VE", "DS"})
describe = code_only(body(prereq, r"public\s+static\s+AlgoPrerequisite\s+Describe\s*\("))
check("scanner.Describe_uses_signature_predicate",
      re.search(r"scannerGroup\s*=\s*AlgoTypeNames\.IsScannerSignature\(\s*algo\.signature\s*\)", describe))
check("scanner.Describe_no_groupType_classification", "groupType" not in describe)
evalv = code_only(body(algos, r"private\s+static\s+CommandResult\s+EvaluateVerification\s*\("))
check("scanner.EvaluateVerification_uses_signature_predicate",
      re.search(r"isShotGroup\s*=\s*AlgoTypeNames\.IsScannerSignature\(\s*algo\.signature\s*\)", evalv))
check("scanner.EvaluateVerification_no_groupType_classification", "groupType" not in evalv)

# ── 5. unknown arguments rejected ─────────────────────────────────────
acc = re.search(r"AlgosCreateAcceptedArguments\s*=\s*new\[\]\s*\{(.*?)\}", mcp, re.S)
accepted = re.findall(r'"(\w+)"', acc.group(1)) if acc else []
reg_tool = re.search(r'Tool\("mt_algos_create",(.*?)\n\s*yield return', registry, re.S)
reg_props = re.findall(r'Prop\("(\w+)"', reg_tool.group(1)) if reg_tool else []
check("mcp_args.accepted_list_matches_registry_schema",
      accepted and sorted(accepted) == sorted(reg_props), f"{sorted(accepted)} vs {sorted(reg_props)}")
validator = body(mcp, r"public\s+static\s+string\?\s+ValidateAlgosCreateArguments\s*\(")
check("mcp_args.validator_lists_accepted_names",
      "Accepted arguments" in validator and "AlgosCreateAcceptedArguments" in validator)
check("mcp_args.validator_points_signature_to_preset_name",
      '"signature"' in validator and "preset_name" in validator)
gate = body(mcp, r"private\s+static\s+string\?\s+ValidateArguments\s*\(")
check("mcp_args.validator_wired_into_gateway",
      re.search(r'toolName\s*==\s*"mt_algos_create"[\s\S]*?ValidateAlgosCreateArguments\(\s*arguments\s*\)', gate))

# ── 8. selector / flag-injection hardening ──────────────────────────
validator_code = code_only(validator)
# Expression-bodied member: read up to its ';' (body() would run on to the next '{').
m = re.search(r"public\s+static\s+bool\s+IsFlagShapedName\s*\([^)]*\)\s*=>([^;]*);", mcp)
flag_shape = m.group(1) if m else ""
m = re.search(r"public\s+static\s+bool\s+IsFlagShaped\s*\([^)]*\)\s*=>([^;]*);", catalog)
core_flag_shape = m.group(1) if m else ""
check("mcp_selectors.flag_shape_is_leading_dash_or_double_dash",
      "StartsWith('-')" in core_flag_shape and 'Contains("--"' in core_flag_shape, core_flag_shape.strip())
check("mcp_selectors.gateway_delegates_to_shared_flag_shape_predicate",
      flag_shape.strip() == "AlgoTypeNames.IsFlagShaped(cleaned)", flag_shape.strip())
check("mcp_selectors.validator_rejects_new_name_that_sanitizes_to_nothing",
      re.search(r"CleanAlgoNewName\([\s\S]*?if\s*\(\s*cleaned\.Length\s*==\s*0\s*\)\s*return", validator_code))
check("mcp_selectors.validator_rejects_flag_shaped_new_name",
      re.search(r'arguments\["new_name"\][\s\S]*?CleanAlgoNewName\([\s\S]*?IsFlagShapedName\(', validator_code))
check("mcp_selectors.validator_rejects_whitespace_preset_name",
      re.search(r'arguments\["preset_name"\][\s\S]*?char\.IsWhiteSpace[\s\S]*?return\s+\$"', validator_code))
check("mcp_selectors.validator_requires_signature_code_preset",
      re.search(r'!IsSignatureCode\(\s*preset\s*\)', validator_code))
check("mcp_selectors.validator_rejects_non_positive_source_algo_id",
      re.search(r'arguments\["source_algo_id"\][\s\S]*?long\.TryParse[\s\S]*?<=\s*0', validator_code))
check("mcp_selectors.builder_never_emits_flag_shaped_name",
      "!IsFlagShapedName(cleanName)" in code_only(build_create))
check("mcp_selectors.builder_no_whitespace_drop_of_preset",
      "presetName.Contains(' ')" not in code_only(build_create))
# ── D3 strict selection / D6 bundled templates fail closed ──────────
requires = code_only(body(catalog, r"public\s+static\s+bool\s+RequiresSignature\s*\("))
check("select.requires_signature_when_type_has_single_and_group",
      "IsScannerSignature" in requires and re.search(r"Any\(\s*s\s*=>\s*!IsScannerSignature", requires))
fam = re.search(r"SignatureFamilies\s*=\s*\{(.*?)\};", catalog, re.S)
fam_pairs = set(re.findall(r'\("(\w+)",\s*AlgorithmGroupType\.(\w+),\s*false\)', fam.group(1))) if fam else set()
check("select.multi_signature_families_are_exact",
      {("VA", "VECTOR"), ("VG", "VECTOR"), ("AV", "AVERAGES"), ("AG", "AVERAGES"), ("SA", "SHOTS"), ("SG", "SHOTS"),
       ("BA", "SHOT_DETECT"), ("BG", "SHOT_DETECT"), ("DS", "DEPTHSHOTS"), ("DG", "DEPTHSHOTS")} <= fam_pairs,
      str(sorted(fam_pairs)))
d3_pos = create.find("signature_required")
check("select.create_fails_signature_required_before_any_scan",
      d3_pos > 0 and "AlgoTypeNames.RequiresSignature(wantGroupType)" in create
      and d3_pos < create.find("conn.AlgoStore.GetAll()") and d3_pos < create.find("FindConfigTemplate"))
check("select.create_rejects_signature_of_another_type",
      re.search(r"!\s*AlgoTypeNames\.IsSignatureOf\(\s*wantGroupType\s*,\s*sigFilter\s*\)[\s\S]{0,40}return\s+CommandResult\.Fail\(\s*\$\"signature_invalid", create))
bundled = code_only(body(algos, r"public\s+static\s+AlgorithmData\?\s+SelectBundledTemplate\s*\("))
check("bundled.no_placeholder_defaults", bundled and '"Template"' not in bundled.replace('string.Equals(name, "Template"', "")
      and '?? "Template"' not in algos and 'signature = t["signature"]?.Value<string>() ?? ""' not in algos)
check("bundled.skips_missing_placeholder_or_mismatched_entries",
      re.search(r"string\.IsNullOrEmpty\(\s*signature\s*\)\s*\|\|\s*string\.IsNullOrEmpty\(\s*name\s*\)\s*\)\s*continue", bundled)
      and re.search(r'string\.Equals\(\s*name\s*,\s*"Template"[^)]*\)\s*\)\s*continue', bundled)
      and re.search(r"!\s*string\.Equals\(\s*AlgoTypeNames\.Resolve\(\s*signature\s*\)\s*,\s*name", bundled))
check("mcp_selectors.handler_refuses_flag_shaped_flag_values",
      re.search(r'"--new-name"[\s\S]*?"--signature"[\s\S]*?"--source-id"[\s\S]*?flag_value_required', create))
check("mcp_selectors.handler_guard_uses_shared_flag_shape_predicate",
      re.search(r'i\s*\+\s*1\s*>=\s*args\.Length\s*\|\|\s*AlgoTypeNames\.IsFlagShaped\(\s*args\[i\s*\+\s*1\]\s*\)', create)
      and 'args[i + 1].StartsWith("-"' not in create)
# The list fallback never restores a hidden raw name.
m = re.search(r"private\s+static\s+string\s+ResolveDisplayName\s*\([^)]*\)\s*(?://[^\n]*\n\s*)*=>([^;]*);", algos)
list_fallback = code_only(m.group(1)) if m else ""
check("display.list_fallback_is_canonical_type_then_neutral",
      re.search(r"DisplayNameOf\(algo\)\s*\?\?\s*AlgoTypeNames\.Resolve\(algo\.signature\)\s*\?\?", list_fallback)
      and "IsHiddenLabel(algo.name)" in list_fallback and "UnlabeledDisplayName" in list_fallback
      and not re.search(r"DisplayNameOf\(algo\)\s*\?\?\s*algo\.name\s*$", list_fallback.strip()),
      list_fallback.strip())

# ── 7. named tests ────────────────────────────────────────────────────
required = {
    T_NAMES: ["VA_resolves_to_Vector", "Legacy_VE_still_resolves_to_Vector", "VG_resolves_to_Vector_Group",
              "AV_resolves_to_Averages", "AG_resolves_to_Averages_Group", "BA_resolves_to_Shot_Detect",
              "BG_resolves_to_Shot_Detect_Group", "DG_resolves_to_Depth_Shots_Group_and_legacy_DSG_still_does",
              "Unknown_signature_resolves_to_null", "Scanner_predicate_covers_group_signatures",
              "Scanner_predicate_excludes_single_signatures", "DisplayName_is_a_non_key_description",
              "DisplayName_of_legacy_row_is_its_non_canonical_name",
              "DisplayName_of_canonical_row_with_label_key_is_null",
              "Label_key_pattern_matches_only_mt_algo_lbl",
              "Mcp_create_new_name_keeps_spaces_and_still_strips_punctuation",
              "Mcp_create_rejects_unknown_signature_argument_and_points_to_preset_name"],
    T_PREREQ: ["VA_without_symbol_is_blocked", "AV_without_symbol_is_blocked",
               "VG_without_symbol_is_exempt_as_scanner", "AG_without_symbol_is_exempt_as_scanner",
               "DG_without_symbol_is_exempt_as_scanner"],
    T_HANDLER: ["Verify_status_by_signature_and_resolution", "Verify_with_symbol_and_market_both_missing",
                "Create_from_legacy_source_writes_canonical_core_name",
                "Create_collides_with_legacy_row_whose_label_is_in_name",
                "Create_rejects_a_core_type_name_as_a_user_label",
                "Create_collides_with_new_style_row_by_description_case_insensitively",
                "Force_bypasses_only_the_duplicate_refusal_and_still_reports_it",
                "Create_rejects_a_label_like_literal_the_client_would_hide",
                "Create_refuses_a_flag_shaped_or_missing_flag_value",
                "Create_refuses_a_trailing_flag_with_no_value",
                "Vector_without_signature_fails_signature_required_listing_VA_and_VG",
                "Vector_with_VG_picks_the_VG_row_even_when_a_VA_row_comes_first",
                "Averages_without_signature_fails_signature_required_listing_AV_and_AG",
                "Averages_with_AV_picks_the_AV_row_even_when_an_AG_row_comes_first",
                "A_signature_of_another_group_type_is_rejected_not_ignored",
                "A_valid_signature_with_no_matching_row_or_template_does_not_fall_back_to_another_variant",
                "Stale_partial_bundled_template_list_fails_closed_and_sends_no_SAVE",
                "Source_with_unknown_signature_and_non_core_name_fails_before_SAVE",
                "Source_with_unknown_signature_even_with_core_type_name_fails_before_SAVE",
                "SelectBundledTemplate_never_returns_a_placeholder_or_mismatched_entry",
                "Cloned_info_does_not_shadow_the_new_label",
                "Duplicate_detection_collides_on_an_info_label_exactly_as_the_list_shows_it",
                "Any_mt_algo_value_is_hidden_from_the_resolver",
                "Rename_rejects_a_reserved_name_before_SAVE",
                "Traffic_probe_sees_a_real_SAVE",
                "Rename_request_recanonicalises_name_and_sets_info_and_description",
                "Rename_request_does_not_add_an_info_argument_the_row_lacks",
                "Generated_mcp_command_round_trips_through_the_REPL_parser_into_CreateAlgo",
                "Create_refuses_a_new_name_with_an_embedded_double_dash_and_sends_no_SAVE",
                "Create_accepts_a_new_name_with_a_single_inner_hyphen",
                "Gateway_and_handler_share_one_flag_shape_predicate",
                "List_never_shows_a_hidden_raw_name_and_falls_back_to_the_canonical_type",
                "List_shows_a_neutral_label_when_the_signature_is_unknown_and_the_name_is_hidden"],
    T_MCP: ["Unknown_signature_argument_is_rejected_at_the_gateway", "Known_arguments_pass_the_gateway",
            "Flag_shaped_new_name_is_rejected_at_the_gateway",
            "Whitespace_preset_name_is_rejected_at_the_gateway",
            "Non_numeric_source_algo_id_is_rejected_at_the_gateway"],
    T_GATEWAY: ["Flag_shaped_new_name_is_rejected_and_never_dispatched",
                "New_name_that_sanitizes_to_nothing_is_rejected_not_replaced_by_the_default",
                "New_name_with_a_single_inner_hyphen_is_accepted",
                "Preset_name_with_whitespace_is_rejected_and_never_dispatched",
                "Preset_name_that_is_not_a_signature_code_is_rejected",
                "Signature_code_preset_name_is_forwarded_as_signature",
                "Invalid_source_algo_id_is_rejected_instead_of_falling_back",
                "Positive_source_algo_id_is_forwarded",
                "Spaced_new_name_survives_the_real_REPL_parser_as_one_token"],
}
srcs = {T_NAMES: t_names, T_PREREQ: t_prereq, T_HANDLER: t_handler, T_MCP: t_mcp, T_GATEWAY: t_gateway}
missing = [f"{os.path.basename(f)}:{t}" for f, ts in required.items() for t in ts if not has_test(srcs[f], t)]
check("tests.named_tests_present", not missing, f"missing: {missing}")
check("tests.scanner_test_cases_cover_groups_and_exclude_singles",
      all(f'[InlineData("{s}")]' in t_names for s in ("SG", "VG", "AG", "BG", "DG", "DSG", "SA", "VA", "AV", "BA")))
verify_rows = re.findall(r'\[InlineData\("(\w+)",\s*AlgorithmGroupType\.\w+,\s*Resolution\.(\w+)', t_handler)
check("tests.verify_handler_covers_VA_VG_AV_AG_BA_x_3_resolutions",
      {(s, r) for s in ("VA", "VG", "AV", "AG", "BA") for r in ("MissingSymbol", "MissingMarket", "Resolved")}
      <= set(verify_rows))
check("tests.gateway_tests_assert_zero_dispatch",
      "Calls.Should().BeEmpty(" in t_gateway and "registry.Register(_algos)" in t_gateway)
check("tests.parser_round_trip_goes_through_real_dispatch",
      "DispatchLine" in t_gateway and re.search(r'"--new-name",\s*"Vector BTC 5m"', t_gateway))
check("tests.handler_double_dash_cases_with_commit_flags",
      all(f'[InlineData("{v}")]' in t_handler for v in ("a--b", "Vector --no-dry-run"))
      and re.search(r'"--new-name",\s*value,\s*"--no-dry-run",\s*"--confirm"', t_handler)
      and '"--new-name", "BTC-5m"' in t_handler)
check("tests.list_test_uses_VA_and_mt_algo_raw_name",
      re.search(r'Row\(710,\s*"VA",[^)]*"mt-algo-1a2b3c"', t_handler) is not None)
check("tests.runtime_injection_case_is_no_dry_run_with_confirm",
      re.search(r'new_name\s*=\s*"--no-dry-run",\s*confirm\s*=\s*true', t_mcp))

static_ok = all(ok for _, ok in results)

# ── dotnet build + targeted tests (required unless explicitly opted out) ──
allow_missing = "--allow-missing-dotnet" in sys.argv
dotnet_ok = True


def run_step(name, cmd, timeout):
    global dotnet_ok
    try:
        p = subprocess.run(cmd, cwd=ROOT, capture_output=True, text=True, timeout=timeout)
    except Exception as e:  # noqa: BLE001
        dotnet_ok = False
        print(f"FAIL  {name}  -- {e}")
        return
    out = p.stdout + p.stderr
    summary = [l.strip() for l in out.splitlines()
               if re.search(r"(Passed|Failed)!|\d+ Error\(s\)|\d+ Warning\(s\)", l)]
    ok = p.returncode == 0
    dotnet_ok &= ok
    print(f"{'PASS' if ok else 'FAIL'}  {name}  {' | '.join(summary) if summary else out.strip()[-400:]}")
    if not ok:
        print(out[-3000:])


if shutil.which("dotnet"):
    run_step("dotnet.build_release", ["dotnet", "build", "MTTextClient.csproj", "-c", "Release", "--nologo"], 900)
    if dotnet_ok:
        run_step("dotnet.test_targeted",
                 ["dotnet", "test", TEST_PROJ, "--nologo", "--filter", TEST_FILTER], 900)
elif allow_missing:
    print("SKIP  dotnet (not on PATH; --allow-missing-dotnet given)")
else:
    dotnet_ok = False
    print("FAIL  dotnet  -- not on PATH (required; pass --allow-missing-dotnet to opt out explicitly)")

passed = sum(ok for _, ok in results)
print(f"\nstatic assertions: {passed}/{len(results)} passed; dotnet: {'ok' if dotnet_ok else 'FAILED'}")
sys.exit(0 if static_ok and dotnet_ok else 1)
