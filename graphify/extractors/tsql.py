"""T-SQL extractor using ScriptDom-based external tool.

When the tsql-extractor .NET CLI is available, it provides higher-accuracy
parsing for SQL Server stored procedures, including:
- CREATE PROCEDURE with T-SQL specific syntax
- EXEC/EXECUTE calls between procedures
- INSERT/UPDATE/DELETE with target table tracking
- Temp tables (#table) and parameters (@param)

Falls back to the generic sql.py extractor when unavailable.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
from pathlib import Path


def try_tsql_extractor(path: Path) -> dict | None:
    """Attempt to use the external tsql-extractor tool (ScriptDom-based).

    Returns extraction result dict if successful, None if tool unavailable.
    The caller should fall back to generic SQL extraction when None is returned.
    """
    exe = _find_tsql_extractor()
    if exe is None:
        return None

    try:
        result = subprocess.run(
            [exe, str(path)],
            capture_output=True,
            text=True,
            timeout=30,
        )
        if result.returncode != 0:
            return None
        data = json.loads(result.stdout)
        if not data.get("nodes") and not data.get("edges"):
            return None
        return data
    except (subprocess.TimeoutExpired, json.JSONDecodeError, OSError):
        return None


def _find_tsql_extractor() -> str | None:
    """Find the tsql-extractor executable from multiple locations."""
    # 1. Environment variable override
    env_exe = os.environ.get("TSQL_EXTRACTOR")
    if env_exe and Path(env_exe).exists():
        return env_exe

    # 2. Relative to this source file (editable install / running from repo)
    local_exe = (
        Path(__file__).resolve().parent.parent.parent
        / "tools" / "tsql-extractor" / "bin" / "Release" / "net10.0" / "TsqlExtractor"
    )
    if local_exe.exists():
        return str(local_exe)

    # 3. Relative to cwd (user runs from project root)
    cwd_exe = (
        Path.cwd() / "tools" / "tsql-extractor" / "bin" / "Release" / "net10.0" / "TsqlExtractor"
    )
    if cwd_exe.exists():
        return str(cwd_exe)

    # 4. Fall back to PATH
    return shutil.which("tsql-extractor")
