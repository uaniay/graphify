"""C# stored procedure call scanner.

Scans C# source code for string literals that reference SQL Server stored
procedures. This enables cross-language linking between C# code and T-SQL
procedure definitions.

Detected patterns:
- Known SP prefixes (DAL_, Form_, Gen_, PU_, V4_)
- EXEC/EXECUTE statements in strings
- CommandText = "ProcName" or new SqlCommand("ProcName")
- Dapper/EF methods: Execute("ProcName"), ExecuteSqlRaw("..."), etc.
"""
from __future__ import annotations

import re
from pathlib import Path

from graphify.extractors.base import _make_id


_SP_PREFIX_RE = re.compile(r"\b(DAL_|Form_|Gen_|PU_|V4_)\w+", re.IGNORECASE)
_EXEC_IN_STRING_RE = re.compile(
    r"EXEC(?:UTE)?\s+(?:@\w+\s*=\s*)?(\[?[\w.]+\]?(?:\.\[?\w+\]?)*)",
    re.IGNORECASE,
)
_COMMAND_TEXT_RE = re.compile(
    r'(?:CommandText|SqlCommand|CommandType)\s*[=(]\s*["\']([^"\']+)["\']',
)
_EXECUTE_METHOD_RE = re.compile(
    r'\.\s*(?:Execute|ExecuteNonQuery|ExecuteReader|ExecuteScalar|ExecuteSqlRaw|'
    r'ExecuteSqlInterpolated|Query|QueryFirst|QuerySingle|QueryMultiple)\s*(?:<[^>]*>)?\s*\(\s*["\']([^"\']+)["\']',
)


def normalize_sp_name(name: str) -> str:
    """Normalize SQL identifier: strip brackets/quotes, extract final segment."""
    name = name.strip()
    if name.startswith("[") and name.endswith("]"):
        name = name[1:-1]
    if name.startswith('"') and name.endswith('"'):
        name = name[1:-1]
    if "." in name:
        name = name.split(".")[-1]
    return name.lower()


def _find_method_at_line(
    line_num: int,
    method_ranges: dict[str, tuple[int, int]],
) -> str | None:
    """Find the method node ID that contains the given line number.

    Args:
        line_num: The line number to locate (1-indexed)
        method_ranges: Dict mapping method_nid -> (start_line, end_line)

    Returns:
        The method node ID if found, None otherwise.
    """
    for nid, (start, end) in method_ranges.items():
        if start <= line_num <= end:
            return nid
    return None


def scan_sp_refs(
    path: Path,
    source: bytes,
    file_nid: str,
    class_nids: dict[str, str],
    method_ranges: dict[str, tuple[int, int]] | None = None,
) -> tuple[list[dict], list[dict]]:
    """Scan C# source for stored procedure references in string literals.

    Args:
        path: Source file path
        source: File content as bytes
        file_nid: Node ID for the source file
        class_nids: Mapping of class label → node ID from AST extraction
        method_ranges: Mapping of method_nid -> (start_line, end_line) for precise caller location

    Returns:
        Tuple of (nodes, edges) for SP call relationships found.
    """
    str_path = str(path)
    text = source.decode("utf-8", errors="replace")
    nodes: list[dict] = []
    edges: list[dict] = []
    seen_sp: set[str] = set()
    seen_edges: set[tuple[str, str]] = set()

    def _find_caller(line_num: int) -> str:
        # First try to find the enclosing method using line ranges
        if method_ranges:
            method_nid = _find_method_at_line(line_num, method_ranges)
            if method_nid:
                return method_nid
        # Fall back to class level if no method found
        best: str | None = None
        for nid in class_nids.values():
            best = nid
        return best or file_nid

    sp_refs: list[tuple[str, int]] = []

    for i, line_text in enumerate(text.splitlines(), 1):
        # Pattern 1: known SP prefixes
        for m in _SP_PREFIX_RE.finditer(line_text):
            sp_refs.append((m.group(0), i))

        # Pattern 2: EXEC inside string
        for m in _EXEC_IN_STRING_RE.finditer(line_text):
            sp_refs.append((normalize_sp_name(m.group(1)), i))

        # Pattern 3: CommandText = "ProcName" or new SqlCommand("ProcName")
        m = _COMMAND_TEXT_RE.search(line_text)
        if m:
            val = m.group(1).strip()
            if val and not val.upper().startswith(
                ("SELECT", "INSERT", "UPDATE", "DELETE", "WITH", "SET")
            ):
                sp_refs.append((normalize_sp_name(val), i))

        # Pattern 4: .Execute("ProcName", ...) / .ExecuteSqlRaw("EXEC ...")
        m = _EXECUTE_METHOD_RE.search(line_text)
        if m:
            val = m.group(1).strip()
            exec_m = _EXEC_IN_STRING_RE.search(val)
            if exec_m:
                sp_refs.append((normalize_sp_name(exec_m.group(1)), i))
            elif not val.upper().startswith(
                ("SELECT", "INSERT", "UPDATE", "DELETE", "WITH", "SET")
            ):
                sp_refs.append((normalize_sp_name(val), i))

    for sp_name, line_num in sp_refs:
        if not sp_name or len(sp_name) < 3:
            continue
        sp_nid = _make_id(sp_name)
        if sp_nid not in seen_sp:
            seen_sp.add(sp_nid)
            nodes.append({
                "id": sp_nid,
                "label": f"{sp_name}()",
                "file_type": "code",
                "source_file": str_path,
                "source_location": f"L{line_num}",
            })

        caller = _find_caller(line_num)
        edge_key = (caller, sp_nid)
        if edge_key not in seen_edges:
            seen_edges.add(edge_key)
            edges.append({
                "source": caller,
                "target": sp_nid,
                "relation": "calls",
                "confidence": "INFERRED",
                "source_file": str_path,
                "source_location": f"L{line_num}",
                "weight": 0.8,
            })

    return nodes, edges


def resolve_cross_file_sp_calls(
    per_file: list[dict],
    paths: list[Path],
    all_nodes: list[dict],
) -> list[dict]:
    """Cross-file resolution: match C# SP references to SQL procedure nodes.

    Pass 1: Build index of procedure nodes from SQL files (label ending in "()")
    Pass 2: Scan C# files for SP references and create edges to matching SQL procs
    """
    # Build SP index from SQL extraction results
    sp_index: dict[str, str] = {}
    for result, path in zip(per_file, paths):
        if path.suffix != ".sql":
            continue
        for node in result.get("nodes", []):
            label = node.get("label", "")
            if label.endswith("()"):
                norm = normalize_sp_name(label.rstrip("()"))
                sp_index[norm] = node["id"]

    if not sp_index:
        return []

    # Build class index and method ranges from C# extraction results
    cs_class_index: dict[int, dict[str, str]] = {}
    cs_method_ranges: dict[int, dict[str, tuple[int, int]]] = {}
    for i, (result, path) in enumerate(zip(per_file, paths)):
        if path.suffix != ".cs":
            continue
        classes: dict[str, str] = {}
        for node in result.get("nodes", []):
            ft = node.get("file_type", "")
            label = node.get("label", "")
            if ft == "code" and not label.endswith(("()", ".cs")):
                classes[label] = node["id"]
        cs_class_index[i] = classes
        # Extract method ranges if available
        method_ranges_data = result.get("csharp_method_ranges")
        if method_ranges_data and isinstance(method_ranges_data, dict):
            cs_method_ranges[i] = method_ranges_data.get("ranges", {})

    new_edges: list[dict] = []
    seen: set[tuple[str, str]] = set()

    for i, path in enumerate(paths):
        if path.suffix != ".cs":
            continue
        try:
            source = path.read_bytes()
        except Exception:
            continue

        str_path = str(path)
        file_nid = _make_id(str_path)
        classes = cs_class_index.get(i, {})
        method_ranges = cs_method_ranges.get(i, {})

        sp_nodes, sp_edges = scan_sp_refs(path, source, file_nid, classes, method_ranges)

        # Resolve: match scanned SP names against the SQL sp_index
        for edge in sp_edges:
            target_id = edge["target"]
            for sp_node in sp_nodes:
                if sp_node["id"] == target_id:
                    sp_label = sp_node["label"].rstrip("()").lower()
                    sp_label_norm = normalize_sp_name(sp_label)
                    if sp_label_norm in sp_index:
                        resolved_target = sp_index[sp_label_norm]
                        edge_key = (edge["source"], resolved_target)
                        if edge_key not in seen:
                            seen.add(edge_key)
                            new_edges.append({
                                "source": edge["source"],
                                "target": resolved_target,
                                "relation": "calls",
                                "confidence": "INFERRED",
                                "source_file": str_path,
                                "source_location": edge.get("source_location", ""),
                                "weight": 0.9,
                            })
                    break

    return new_edges
