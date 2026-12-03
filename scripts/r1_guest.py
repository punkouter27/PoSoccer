"""A guest creature on this app's pitch: the Unitree R1 driven by an UNCHANGED portable UNITE brain.

    uv run --no-project --python 3.12 --with mujoco==4.1.0 --with onnxruntime --with onnx --with numpy \\
        python scripts/r1_guest.py --policy <...>/policy.onnx [--seconds 30] [--replay trace.npz] [--json out.json]

PoSoccer itself is a Unity ML-Agents game on a 2D Physics2D pitch (AGENTS.md "PoSoccer override"): it has no MJCF
and no Python simulator, and UNITE RULES.md section 5 makes it a consumer only. So this module builds a minimal
MuJoCo host whose floor is this app's pitch surface, read from the scene the game plays:

* pitch size: ``pitchHalfExtents`` in ``Assets/_Project/Scenes/SCN_Training.unity`` (18 x 27 m half extents),
* turf friction: ``_tractionMu`` in the same scene (1.2, "studs on turf", ``Agent_Soccer.cs`` tooltip),
* the 0.43 kg, 0.11 m ball (``Agent_BallHeight.cs`` ``_ballRadius``, ``Agent_Soccer.cs`` kick tooltip) on the spot.

What is the brain's, read in place and never copied into this repo (R26/R27): the ``.onnx`` + sidecar, and the
R1 ``creature.xml`` + ``contract.json`` under ``<workspace>/PoPunkouterSoftware/docs/unite``. Every interface
number (slots, scales, mask, defaults, action scales, soft limits, physics option) comes from the contract.

The 131/28 role interface (RoleObs / RoleActionMap) is implemented here, self-contained: this repo has no other
one. ``--golden`` proves it against the creature's ``golden_role_obs.npz`` to 1e-5.

Targets UNITE contract v3 on MuJoCo 4.1.0 (R17/R46). R14: the loader refuses a brain whose sidecar contract
major, MuJoCo or hashes (interface, morphology, physics, policy) differ from the contract it would drive, before
any physics runs. There is no override; a refusal is recorded in ``--json`` and the host scene still compiles
and is asserted. ``--replay`` still compares the 131
observations (no brain needed); the 28 actions are compared only for a brain the contract accepts.

Scenario (same as the other apps): stand at command 0 for ``--seconds`` with a base-velocity kick every 5 s.
Fall = pelvis below 0.55 x home height or |g_z| < 0.3.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import pathlib
import re
import subprocess
import sys
import tempfile
from collections.abc import Sequence
from dataclasses import dataclass

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[1]
WORKSPACE = ROOT.parent
UNITE_REPO = WORKSPACE / "PoPunkouterSoftware"
UNITE = UNITE_REPO / "docs" / "unite"
CREATURE = "unitree_r1_a5"
CREATURE_DIR = UNITE / "creatures" / CREATURE
VERIFY = UNITE / "tools" / "verify_policy.py"
PITCH_SCENE = ROOT / "Assets" / "_Project" / "Scenes" / "SCN_Training.unity"

ROLE_SLOTS = (
    "joint_pos_rel",
    "joint_vel",
    "prev_action",
    "base_ang_vel",
    "projected_gravity",
    "velocity_commands",
    "gait_phase",
    "role_mask",
    "morphology_desc",
)
CONTRACT_MAJOR = 3  # UNITE contract major this runtime implements (R46)
MUJOCO_PIN = "4.1.0"  # the MuJoCo the v3 contract pins (R17)
GAIT_PERIOD_S = 0.8  # default; the sidecar's gait_period_s wins when present
MOVING_COMMAND_THRESHOLD = 0.1
PUSHES = ((0.0, 0.5), (0.5, 0.0), (0.0, -0.5), (-0.5, 0.0))
SPAWN_XY = (-3.0, 0.0)  # own half, 3 m from the ball on the centre spot
BALL_RADIUS_M = 0.11  # Agent_BallHeight.cs _ballRadius / Agent_HeuristicBot.cs BALL_RADIUS
BALL_MASS_KG = 0.43  # Agent_Soccer.cs kick-impulse tooltip, Agent_EditMode_CheckpointTags.cs m_Mass=0.43
INTEGRATORS = {0: "Euler", 1: "RK4", 2: "implicit", 3: "implicitfast"}
CONES = {0: "pyramidal", 1: "elliptic"}
SOLVERS = {0: "PGS", 1: "CG", 2: "Newton"}
JACOBIANS = {0: "dense", 1: "sparse", 2: "auto"}


class ContractMismatch(RuntimeError):
    """The policy does not match the contract it would drive (R14): refuse, never degrade."""


# ------------------------------------------------------------------------------------------------ contract


def load_contract() -> dict:
    p = CREATURE_DIR / "contract.json"
    if not p.is_file():
        raise SystemExit(f"no UNITE contract for {CREATURE} at {p}; stop and report (R28)")
    c = json.loads(p.read_text(encoding="utf-8"))
    major = int(c.get("contract_version", 1))
    if major != CONTRACT_MAJOR:
        raise SystemExit(
            f"contract is UNITE v{major}, this runtime implements v{CONTRACT_MAJOR}; stop and report (R46)"
        )
    if c["physics"]["mujoco"] != MUJOCO_PIN:
        raise SystemExit(f"contract pins mujoco {c['physics']['mujoco']}, this runtime {MUJOCO_PIN} (R17)")
    return c


def check_mujoco(version: str, contract: dict) -> None:
    """R17: one MuJoCo per contract; a different one is a different contract."""
    if version != contract["physics"]["mujoco"]:
        raise SystemExit(f"mujoco {version} is installed but the contract pins {contract['physics']['mujoco']} (R17)")


# ------------------------------------------------------------------------------------------------ role interface


def quat_to_mat(q: Sequence[float]) -> np.ndarray:
    """(w, x, y, z) -> 3x3 rotation matrix, MuJoCo convention."""
    w, x, y, z = (float(v) for v in q)
    n = w * w + x * x + y * y + z * z
    if n < 1e-12:
        return np.eye(3)
    s = 2.0 / n
    return np.array(
        [
            [1 - s * (y * y + z * z), s * (x * y - z * w), s * (x * z + y * w)],
            [s * (x * y + z * w), 1 - s * (x * x + z * z), s * (y * z - x * w)],
            [s * (x * z - y * w), s * (y * z + x * w), 1 - s * (x * x + y * y)],
        ]
    )


def projected_gravity(quat: Sequence[float]) -> np.ndarray:
    """World (0, 0, -1) in the pelvis frame: R^T g."""
    return quat_to_mat(quat).T @ np.array([0.0, 0.0, -1.0])


@dataclass
class RoleState:
    """What the observation needs, in contract joint order."""

    q: np.ndarray
    dq: np.ndarray
    imu_quat: np.ndarray  # (w, x, y, z) pelvis in world
    gyro: np.ndarray  # free-joint angular velocity (body frame)

    @classmethod
    def from_mjdata(cls, d, qadr, vadr, root_q: int, root_v: int) -> RoleState:
        return cls(
            q=np.asarray(d.qpos[qadr], dtype=np.float64).copy(),
            dq=np.asarray(d.qvel[vadr], dtype=np.float64).copy(),
            imu_quat=np.asarray(d.qpos[root_q + 3 : root_q + 7], dtype=np.float64).copy(),
            gyro=np.asarray(d.qvel[root_v + 3 : root_v + 6], dtype=np.float64).copy(),
        )


class RoleObs:
    """131 floats, role ordered, zero where the body has no joint for a role (R6, R8)."""

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        self.roles = list(contract["roles"]["canonical_order"])
        self.n_roles = len(self.roles)
        self.mask = np.asarray(contract["roles"]["mask"], dtype=np.float64)
        self.slots = {
            s["name"]: (int(s["start"]), int(s["size"]), float(s["scale"])) for s in contract["observation"]["slots"]
        }
        missing = [n for n in ROLE_SLOTS if n not in self.slots]
        # UNITE v3 before the morphology_desc change named the last slot morphology_onehot (same 8 floats)
        if missing == ["morphology_desc"] and "morphology_onehot" in self.slots:
            missing = []
        self.morph_slot = "morphology_desc" if "morphology_desc" in self.slots else "morphology_onehot"
        if missing:
            raise ContractMismatch(f"contract is missing observation slots {missing}")
        if contract["observation"].get("normalizer", {}).get("kind", "none") != "none":
            raise ContractMismatch("contract declares an observation normalizer this runtime does not implement")
        self.n_obs = int(contract["observation"]["n_obs"])
        self.onehot_size = int(contract["roles"]["morphology_onehot_size"])
        self.morphology_id = int(contract["roles"]["morphology_id"])
        # UNITE role_obs.py: the 8 continuous physical descriptors from the contract, else the legacy one-hot
        if "morphology_desc" in contract["roles"]:
            self.morphology_desc = np.asarray(contract["roles"]["morphology_desc"], dtype=np.float64)
        else:
            self.morphology_desc = np.zeros(self.onehot_size)
            if 0 <= self.morphology_id < self.onehot_size:
                self.morphology_desc[self.morphology_id] = 1.0
        index = {n: i for i, n in enumerate(joint_names)}
        self.joint_of_role: dict[int, int] = {}
        self.default_of_role = np.zeros(self.n_roles)
        for j in contract["morphology"]["joints"]:
            if j.get("role") in self.roles and j["name"] in index:
                r = self.roles.index(j["role"])
                self.joint_of_role[r] = index[j["name"]]
                self.default_of_role[r] = float(j.get("default") or 0.0)

    def build(self, state: RoleState, prev_action, command=(0.0, 0.0, 0.0), *, phase: float) -> np.ndarray:
        """``phase`` is the gait phase in cycles (t / gait_period); only its fractional part matters."""
        pos, vel, act = np.zeros(self.n_roles), np.zeros(self.n_roles), np.zeros(self.n_roles)
        prev = np.asarray(prev_action, dtype=np.float64).reshape(-1)
        for r, j in self.joint_of_role.items():
            if self.mask[r] == 0:
                continue
            pos[r] = float(state.q[j]) - self.default_of_role[r]
            vel[r] = float(state.dq[j])
            act[r] = float(prev[r])
        cmd = np.zeros(3)
        c = np.asarray(command, dtype=np.float64).reshape(-1)
        cmd[: min(3, c.size)] = c[:3]
        if float(np.linalg.norm(cmd)) >= MOVING_COMMAND_THRESHOLD:
            gait = np.array([math.sin(2.0 * math.pi * phase), math.cos(2.0 * math.pi * phase)])
        else:
            gait = np.zeros(2)
        blocks = {
            "joint_pos_rel": pos,
            "joint_vel": vel,
            "prev_action": act,
            "base_ang_vel": np.asarray(state.gyro, dtype=np.float64).reshape(3),
            "projected_gravity": projected_gravity(state.imu_quat),
            "velocity_commands": cmd,
            "gait_phase": gait,
            "role_mask": self.mask,
            self.morph_slot: self.morphology_desc,
        }
        obs = np.zeros(self.n_obs, dtype=np.float32)
        for name, values in blocks.items():
            start, size, scale = self.slots[name]
            if len(values) != size:
                raise ContractMismatch(f"slot {name}: built {len(values)} values, contract says {size}")
            obs[start : start + size] = np.asarray(values, dtype=np.float64) * scale
        return obs


class RoleActionMap:
    """28 raw role actions -> joint position targets: clip(default + a * scale, soft lo, soft hi) (R7).

    ``a`` itself is not clipped. Masked roles and joints without a role are held at their contract default.
    """

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        self.roles = list(contract["roles"]["canonical_order"])
        self.mask = np.asarray(contract["roles"]["mask"], dtype=np.float64)
        n = len(joint_names)
        index = {nm: i for i, nm in enumerate(joint_names)}
        factor = float(contract["action"]["soft_limit_factor"])
        self.default, self.scale = np.zeros(n), np.zeros(n)
        self.lo, self.hi = np.zeros(n), np.zeros(n)
        self.joint_of_role: dict[int, int] = {}
        for j in contract["morphology"]["joints"]:
            i = index.get(j["name"])
            if i is None:
                continue
            self.default[i] = float(j.get("default") or 0.0)
            self.scale[i] = float(j.get("action_scale") or 0.0)
            lo, hi = (float(x) for x in j["range"])
            mid, half = 0.5 * (lo + hi), 0.5 * (hi - lo) * factor
            self.lo[i], self.hi[i] = mid - half, mid + half
            if j.get("role") in self.roles:
                self.joint_of_role[self.roles.index(j["role"])] = i

    def targets(self, action) -> np.ndarray:
        a = np.asarray(action, dtype=np.float64).reshape(-1)
        if a.size != len(self.roles):
            raise ValueError(f"action has {a.size} values, the role interface wants {len(self.roles)}")
        q = self.default.copy()
        for r, j in self.joint_of_role.items():
            if self.mask[r] != 0:
                q[j] = min(max(self.default[j] + a[r] * self.scale[j], self.lo[j]), self.hi[j])
        return q


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def sidecar_check(policy: pathlib.Path, n_io: tuple[int, int], contract: dict) -> dict:
    """R10/R13/R14: refuse unless the sidecar pins this contract and this exact onnx. Returns the sidecar."""
    sc_path = policy.with_suffix(".json")
    if not sc_path.is_file():
        raise ContractMismatch(f"{policy.name} has no sidecar ({sc_path.name}); R10 requires one")
    sc = json.loads(sc_path.read_text(encoding="utf-8"))
    foreign = bool(sc.get("creature")) and sc["creature"] != contract["creature"]
    problems = []
    want_io = (int(contract["observation"]["n_obs"]), int(contract["action"]["n_action"]))
    if n_io != want_io:
        problems.append(f"onnx io {n_io[0]}->{n_io[1]} is not the role interface {want_io[0]}->{want_io[1]}")
    if (int(sc.get("n_obs", -1)), int(sc.get("n_action", -1))) != want_io:
        problems.append(f"sidecar io {sc.get('n_obs')}->{sc.get('n_action')} != contract {want_io}")
    # R46: compatible only within one major; a sidecar without contract_version predates R46 and is v1.
    major, want_major = int(sc.get("contract_version", 1)), int(contract["contract_version"])
    if major != want_major:
        problems.append(f"brain is UNITE v{major} but the contract is v{want_major} (R46)")
    if sc.get("mujoco") != contract["physics"]["mujoco"]:
        problems.append(f"brain mujoco {sc.get('mujoco')} != contract {contract['physics']['mujoco']} (R17)")
    keys = ("interface_sha256",) if foreign else ("interface_sha256", "morphology_sha256", "physics_sha256")
    for k in keys:
        if sc.get(k) != contract["hashes"][k]:
            problems.append(f"sidecar {k} {str(sc.get(k))[:16]}... != contract {contract['hashes'][k][:16]}...")
    if sc.get("policy_sha256") != sha256_file(policy):
        problems.append("sidecar policy_sha256 does not match the onnx")
    if problems:
        raise ContractMismatch("policy incompatible: " + "; ".join(problems))
    sc["_foreign"] = foreign
    return sc


class Onnx:
    def __init__(self, path: pathlib.Path):
        import onnxruntime as ort

        self.session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
        self.input_name = self.session.get_inputs()[0].name
        self.io = (int(self.session.get_inputs()[0].shape[-1]), int(self.session.get_outputs()[0].shape[-1]))

    def act(self, obs) -> np.ndarray:
        out = self.session.run(None, {self.input_name: np.asarray(obs, np.float32).reshape(1, -1)})[0]
        return np.asarray(out, np.float32).reshape(-1)


# ------------------------------------------------------------------------------------------------ host scene


def pitch_surface() -> dict:
    """The pitch the game plays on, read from its training scene (not restated here)."""
    text = PITCH_SCENE.read_text(encoding="utf-8")
    m = re.search(r"pitchHalfExtents: \{x: ([\d.]+), y: ([\d.]+)\}", text)
    mu = re.search(r"_tractionMu: ([\d.]+)", text)
    if not (m and mu):
        raise SystemExit(f"pitchHalfExtents / _tractionMu not found in {PITCH_SCENE}")
    return {"half_extents_m": [float(m.group(1)), float(m.group(2))], "mu": float(mu.group(1))}


def host_xml(c: dict, pitch: dict) -> str:
    o = c["physics"]["option"]
    joints = {j["name"]: j for j in c["morphology"]["joints"]}
    root_z = float(c["morphology"]["bodies"][c["morphology"]["root_body"]]["pos"][2])
    key = []
    for n in c["morphology"]["qpos_names"]:
        if n.endswith("[0]"):
            key.append(SPAWN_XY[0])
        elif n.endswith("[1]"):
            key.append(SPAWN_XY[1])
        elif n.endswith("[2]"):
            key.append(root_z)
        elif n.endswith("[3]"):
            key.append(1.0)
        elif n[-3:] in ("[4]", "[5]", "[6]"):
            key.append(0.0)
        else:
            key.append(float(joints[n].get("default") or 0.0))
    ball = [0.0, 0.0, BALL_RADIUS_M, 1, 0, 0, 0]
    hx, hy = pitch["half_extents_m"]
    mu = pitch["mu"]
    # The pitch geom outranks the creature's priority-1 collision geoms, so turf friction (sliding mu only, as in
    # the 2D game; MuJoCo default torsional/rolling) and condim 3 are what the feet actually get.
    return f"""<mujoco model="posoccer_pitch_with_{CREATURE}">
  <compiler angle="radian" autolimits="true"/>
  <worldbody>
    <light name="sun" pos="0 0 6" dir="0 0 -1" directional="true"/>
    <geom name="floor" type="plane" size="{hx:g} {hy:g} 0.05" rgba="0.18 0.45 0.2 1" priority="2"
      friction="{mu:g} 0.005 0.0001" condim="3"/>
    <body name="ball" pos="0 0 {BALL_RADIUS_M:g}">
      <freejoint name="ball_free"/>
      <geom name="ball" type="sphere" size="{BALL_RADIUS_M:g}" mass="{BALL_MASS_KG:g}" rgba="1 1 1 1"/>
    </body>
  </worldbody>
  <include file="{(CREATURE_DIR / "creature.xml").as_posix()}"/>
  <option timestep="{o["timestep"]:g}" integrator="{INTEGRATORS[int(o["integrator"])]}" cone="{CONES[int(o["cone"])]}"
    solver="{SOLVERS[int(o["solver"])]}" jacobian="{JACOBIANS[int(o["jacobian"])]}" iterations="{int(o["iterations"])}"
    ls_iterations="{int(o["ls_iterations"])}" impratio="{o["impratio"]:g}" tolerance="{o["tolerance"]:g}"
    gravity="{" ".join(f"{g:g}" for g in o["gravity"])}"/>
  <keyframe><key name="home" qpos="{" ".join(f"{v:.6g}" for v in ball + key)}"/></keyframe>
</mujoco>
"""


def assert_physics(m, contract: dict) -> dict:
    """R15/R19: the contract's solver block survived the include, and timestep x decimation == control_dt."""
    p = contract["physics"]
    o = p["option"]
    got = {
        "timestep": m.opt.timestep,
        "integrator": int(m.opt.integrator),
        "cone": int(m.opt.cone),
        "solver": int(m.opt.solver),
        "jacobian": int(m.opt.jacobian),
        "iterations": int(m.opt.iterations),
        "ls_iterations": int(m.opt.ls_iterations),
        "impratio": m.opt.impratio,
        "tolerance": m.opt.tolerance,
        "gravity": [float(g) for g in m.opt.gravity],
    }
    for k, v in got.items():
        want = o[k]
        bad = v != list(want) if isinstance(v, list) else abs(float(v) - float(want)) > 1e-12
        if bad:
            raise SystemExit(f"R15: model {k} = {v}, contract says {want}")
    if abs(o["timestep"] * int(p["decimation"]) - float(p["control_dt"])) > 1e-12:
        raise SystemExit("R19: timestep x decimation != control_dt")
    return got


# ------------------------------------------------------------------------------------------------ run / replay


def compile_host(c: dict, pitch: dict):
    """The host MJCF (pitch + ball + creature) compiled, with the contract physics asserted (R15)."""
    import mujoco

    with tempfile.TemporaryDirectory() as td:
        xml = pathlib.Path(td) / "host.xml"
        xml.write_text(host_xml(c, pitch), encoding="utf-8")
        m = mujoco.MjModel.from_xml_path(str(xml))
    return m, assert_physics(m, c)


def run(policy: pathlib.Path, seconds: float) -> dict:
    import mujoco

    pitch = pitch_surface()
    c = load_contract()
    nn = Onnx(policy)
    sc = sidecar_check(policy, nn.io, c)  # R14: refuses before any physics runs
    m, option = compile_host(c, pitch)
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, 0)
    mujoco.mj_forward(m, d)
    names = [j["name"] for j in c["morphology"]["joints"]]
    obs_b, act_m = RoleObs(c, names), RoleActionMap(c, names)
    jid = [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, n) for n in names]
    qadr, vadr = np.array([m.jnt_qposadr[i] for i in jid]), np.array([m.jnt_dofadr[i] for i in jid])
    fj = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "floating_base_joint")
    rq, rv = int(m.jnt_qposadr[fj]), int(m.jnt_dofadr[fj])
    act_ids = np.array(
        [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_ACTUATOR, j["actuator"]) for j in c["morphology"]["joints"]]
    )
    if (act_ids < 0).any():
        raise SystemExit("an actuator named by the contract is missing from the compiled model")
    dec, dt = int(c["physics"]["decimation"]), float(c["physics"]["control_dt"])
    period = float(sc.get("gait_period_s") or GAIT_PERIOD_S)
    home_z = float(d.qpos[rq + 2])
    xy0 = d.qpos[rq : rq + 2].copy()
    ball_q = int(m.jnt_qposadr[mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "ball_free")])
    ball0 = d.qpos[ball_q : ball_q + 3].copy()
    floor = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "floor")
    prev = np.zeros(len(obs_b.roles), np.float32)
    cmd = (0.0, 0.0, 0.0)
    falls, fallen, worst_tilt = 0, False, 0.0
    contact = None
    steps, every = int(round(seconds / dt)), int(round(5.0 / dt))
    for k in range(steps):
        if k > 0 and k % every == 0:
            dv = PUSHES[(k // every - 1) % len(PUSHES)]
            d.qvel[rv] += dv[0]
            d.qvel[rv + 1] += dv[1]
        state = RoleState.from_mjdata(d, qadr, vadr, rq, rv)
        a = nn.act(obs_b.build(state, prev, cmd, phase=k * dt / period))
        d.ctrl[act_ids] = act_m.targets(a)
        for _ in range(dec):
            mujoco.mj_step(m, d)
        prev = a
        g = projected_gravity(d.qpos[rq + 3 : rq + 7])
        worst_tilt = max(worst_tilt, float(np.degrees(np.arccos(np.clip(-g[2], -1.0, 1.0)))))
        down = d.qpos[rq + 2] < 0.55 * home_z or abs(g[2]) < 0.3
        if down and not fallen:
            falls += 1
        fallen = bool(down)
        if contact is None:
            for i in range(d.ncon):
                ct = d.contact[i]
                if floor in (ct.geom1, ct.geom2) and m.geom_bodyid[ct.geom2 if ct.geom1 == floor else ct.geom1] > 1:
                    contact = {
                        "foot_geom": mujoco.mj_id2name(
                            m, mujoco.mjtObj.mjOBJ_GEOM, int(ct.geom2 if ct.geom1 == floor else ct.geom1)
                        ),
                        "friction": [round(float(x), 6) for x in ct.friction],
                        "condim": int(ct.dim),
                        "solref": [float(x) for x in ct.solref],
                        "solimp": [float(x) for x in ct.solimp],
                    }
                    break
    return {
        "app": "PoSoccer",
        "runtime": "scripts/r1_guest.py (self-contained RoleObs, RoleActionMap, sidecar_check) + mujoco + onnxruntime CPU",
        "mujoco": mujoco.__version__,
        "contract_mujoco": c["physics"]["mujoco"],
        "contract_version": int(c["contract_version"]),
        "contract_hashes_16": {k: v[:16] for k, v in c["hashes"].items() if k.endswith("sha256")},
        "scene": (
            "minimal MuJoCo host: PoSoccer has no MJCF (Unity ML-Agents, 2D Physics2D pitch); floor = the pitch "
            "from SCN_Training.unity (pitchHalfExtents, _tractionMu), 0.43 kg / 0.11 m ball on the centre spot, "
            f"+ UNITE {CREATURE} creature.xml; contract <option> applied and asserted (R15)"
        ),
        "pitch": pitch,
        "floor": {
            "friction": [float(x) for x in m.geom_friction[floor]],
            "condim": int(m.geom_condim[floor]),
            "priority": int(m.geom_priority[floor]),
        },
        "foot_floor_contact_used": contact,
        "physics_option_asserted": option,
        "policy": str(policy),
        "policy_sha256": sha256_file(policy),
        "trained_for": sc.get("creature"),
        "foreign": sc["_foreign"],
        "seconds": seconds,
        "spawn_xy": list(SPAWN_XY),
        "pushes_mps": [list(p) for p in PUSHES],
        "falls": falls,
        "standing_at_end": not fallen,
        "height_start_end": [round(home_z, 3), round(float(d.qpos[rq + 2]), 3)],
        "worst_tilt_deg": round(worst_tilt, 2),
        "drift_m": round(float(np.linalg.norm(d.qpos[rq : rq + 2] - xy0)), 3),
        "ball_moved_m": round(float(np.linalg.norm(d.qpos[ball_q : ball_q + 3] - ball0)), 4),
    }


def replay(policy: pathlib.Path, trace: pathlib.Path) -> dict:
    """Same sensor stream -> same 131 floats (always) -> same 28 actions (only for a brain the contract accepts)."""
    c = load_contract()
    nn = Onnx(policy)
    try:
        sc, refused = sidecar_check(policy, nn.io, c), None
    except ContractMismatch as exc:  # R14: the brain is not run; the observation half is still checked
        sc, refused = {}, str(exc)
    period = float(sc.get("gait_period_s") or GAIT_PERIOD_S)
    z = np.load(trace)
    obs_b = RoleObs(c, [str(n) for n in z["joint_names"]])
    obs_err, act_err = 0.0, (None if refused else 0.0)
    for i in range(z["obs"].shape[0]):
        s = RoleState(q=z["q"][i], dq=z["dq"][i], imu_quat=z["quat"][i], gyro=z["gyro"][i])
        obs = obs_b.build(s, z["prev"][i], (0.0, 0.0, 0.0), phase=float(z["t"][i]) / period)
        obs_err = max(obs_err, float(np.abs(obs - z["obs"][i]).max()))
        if act_err is not None:
            act_err = max(act_err, float(np.abs(nn.act(obs) - z["act"][i]).max()))
    out = {
        "trace": str(trace),
        "replayed_steps": int(z["obs"].shape[0]),
        "max_obs_diff": obs_err,
        "obs_identical_to_1e-5": obs_err <= 1e-5,
        "max_action_diff": act_err,
        "identical_to_1e-5": bool(act_err is not None and obs_err <= 1e-5 and act_err <= 1e-5),
    }
    if refused:
        out["actions_not_compared"] = f"R14 refused the brain: {refused}"
    return out


def golden(contract: dict | None = None) -> dict:
    """Reproduce the creature's golden_role_obs.npz with this module's RoleObs (R12)."""
    c = contract or load_contract()
    z = np.load(CREATURE_DIR / "golden_role_obs.npz")
    if str(z["interface_sha256_16"][0]) != c["hashes"]["interface_sha256_16"]:
        raise ContractMismatch("golden was written against a different interface")
    names = [j["name"] for j in c["morphology"]["joints"]]
    b = RoleObs(c, names)
    err = 0.0
    for i in range(z["obs"].shape[0]):
        jp, jv = json.loads(str(z["joint_pos_json"][i])), json.loads(str(z["joint_vel_json"][i]))
        s = RoleState(
            q=np.array([jp.get(n, 0.0) for n in names]),
            dq=np.array([jv.get(n, 0.0) for n in names]),
            imu_quat=z["pelvis_quat"][i],
            gyro=z["pelvis_angvel"][i],
        )
        obs = b.build(s, z["prev_action"][i], z["command"][i], phase=float(z["gait_phase"][i]))
        err = max(err, float(np.abs(obs - z["obs"][i]).max()))
    return {"samples": int(z["obs"].shape[0]), "max_diff": err, "within_1e-5": err <= 1e-5}


def verify_portable(policy: pathlib.Path) -> dict:
    r = subprocess.run(
        [sys.executable, str(VERIFY), str(policy), "--creature", CREATURE, "--verify-sidecar", "--require-portable"],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        env={**os.environ, "PYTHONIOENCODING": "utf-8"},
    )
    lines = (r.stdout + r.stderr).strip().splitlines()
    return {"exit": r.returncode, "output": [ln[:600] for ln in lines[-8:]]}


def main() -> int:
    ap = argparse.ArgumentParser(description="Drive the UNITE R1 on this app's pitch with an unchanged brain")
    ap.add_argument("--policy", required=True, type=pathlib.Path)
    ap.add_argument("--seconds", type=float, default=30.0)
    ap.add_argument("--replay", type=pathlib.Path, help="trace.npz recorded by another app")
    ap.add_argument("--json", type=pathlib.Path)
    a = ap.parse_args()
    import mujoco

    policy = a.policy.resolve()
    check_mujoco(mujoco.__version__, load_contract())
    res: dict = {"app": "PoSoccer", "golden_role_obs": golden()}
    try:
        res.update(run(policy, a.seconds))
    except ContractMismatch as exc:
        c = load_contract()
        m, option = compile_host(c, pitch_surface())  # the host still compiles and holds the contract physics
        sc_path = policy.with_suffix(".json")
        sc = json.loads(sc_path.read_text(encoding="utf-8")) if sc_path.is_file() else {}
        res.update(
            {
                "refused": f"R14 {exc}",
                "mujoco": mujoco.__version__,
                "contract_mujoco": c["physics"]["mujoco"],
                "contract_version": int(c["contract_version"]),
                "sidecar_contract_version": int(sc.get("contract_version", 1)) if sc else None,
                "sidecar_mujoco": sc.get("mujoco"),
                "scene_compiled": {"nq": int(m.nq), "nbody": int(m.nbody), "physics_option_asserted": option},
                "policy": str(policy),
                "policy_sha256": sha256_file(policy),
                "contract_hashes_16": {k: v[:16] for k, v in c["hashes"].items() if k.endswith("sha256")},
                "sidecar_hashes_16": {
                    k: str(v)[:16]
                    for k, v in json.loads(policy.with_suffix(".json").read_text(encoding="utf-8")).items()
                    if k in ("interface_sha256", "morphology_sha256", "physics_sha256", "policy_sha256")
                }
                if policy.with_suffix(".json").is_file()
                else None,
            }
        )
        print(f"REFUSED (R14): {exc}")
    if a.replay:
        res["replay"] = replay(policy, a.replay.resolve())
    res["verify_policy"] = verify_portable(policy)
    print(json.dumps(res, indent=2))
    if a.json:
        a.json.parent.mkdir(parents=True, exist_ok=True)
        a.json.write_text(json.dumps(res, indent=2) + "\n", encoding="utf-8")
    ok = (
        res["golden_role_obs"]["within_1e-5"]
        and "refused" not in res
        and res["falls"] == 0
        and res.get("replay", {}).get("identical_to_1e-5", True)
    )
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
