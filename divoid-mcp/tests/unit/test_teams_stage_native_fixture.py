"""The staging hook requires a complete pinned source closure before installing native cases."""

import importlib.util
from pathlib import Path

import pytest


def test_stage_hook_refuses_incomplete_pinned_modules(tmp_path):
    source = Path(__file__).resolve().parents[1] / "native/teams_windows_stage_fixture.py"
    specification = importlib.util.spec_from_file_location("stage_fixture_contract", source)
    fixture = importlib.util.module_from_spec(specification)
    specification.loader.exec_module(fixture)
    with pytest.raises(ValueError, match="Pinned staging module is missing"):
        fixture.install_stage_cases({}, tmp_path)
