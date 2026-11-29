"""The R1 guest's role interface against the UNITE contract (skips on a checkout without the UNITE dir)."""

import importlib.util
import json
import pathlib
import sys

import pytest

np = pytest.importorskip("numpy")

# Registered in sys.modules before exec: the module's dataclasses resolve their own module by name.
_spec = importlib.util.spec_from_file_location(
    "r1_guest", pathlib.Path(__file__).resolve().parents[1] / "scripts" / "r1_guest.py"
)
guest = importlib.util.module_from_spec(_spec)
sys.modules["r1_guest"] = guest
_spec.loader.exec_module(guest)
CONTRACT = guest.CREATURE_DIR / "contract.json"
pytestmark = pytest.mark.skipif(not CONTRACT.is_file(), reason="PoPunkouterSoftware/docs/unite not beside this repo")


@pytest.fixture(scope="module")
def contract():
    return json.loads(CONTRACT.read_text(encoding="utf-8"))


def test_reproduces_the_golden_role_obs(contract):
    res = guest.golden(contract)
    assert res["samples"] > 0
    assert res["max_diff"] <= 1e-5


def test_action_map_clips_to_soft_limits_and_holds_masked_roles(contract):
    names = [j["name"] for j in contract["morphology"]["joints"]]
    amap = guest.RoleActionMap(contract, names)
    np.testing.assert_allclose(amap.targets(np.zeros(28)), amap.default)
    big = amap.targets(np.full(28, 1e3))
    assert np.all(big <= amap.hi + 1e-12) and np.all(big >= amap.lo - 1e-12)
    factor = contract["action"]["soft_limit_factor"]
    lo, hi = contract["morphology"]["joints"][0]["range"]
    assert amap.hi[0] - amap.lo[0] == pytest.approx(factor * (hi - lo))


def test_pitch_surface_is_read_from_the_training_scene():
    p = guest.pitch_surface()
    assert p["half_extents_m"][0] > 0 and p["half_extents_m"][1] > 0
    assert p["mu"] > 0
