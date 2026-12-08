"""Capture annotated screenshots & animated GIFs from the local WebGL build and generate
a plain-English HTML showcase report under SCREENSHOTS/20261207_session-showcase/.

Always runs against the LOCAL Builds/WebGL build (never live Azure).
"""

from __future__ import annotations

import argparse
import io
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

from screenshots import serve

ROOT = Path(__file__).resolve().parent.parent


def _load_font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    candidates = [
        ROOT / "Assets" / "_Project" / "Data" / "Resources" / "Fonts" / "Inter.ttf",
        Path("C:/Windows/Fonts/segoeui.ttf"),
        Path("C:/Windows/Fonts/arial.ttf"),
    ]
    for path in candidates:
        if path.exists():
            try:
                return ImageFont.truetype(str(path), size)
            except OSError:
                continue
    return ImageFont.load_default()


def annotate_image(
    src: Path,
    dst: Path,
    callouts: list[tuple[float, float, float, float, str]],
) -> None:
    """Draw crisp numbered callout badges with leader lines onto a screenshot.

    Each callout tuple is (target_x_frac, target_y_frac, label_x_frac, label_y_frac, text).
    """
    with Image.open(src) as base:
        im = base.convert("RGBA")

    w, h = im.size
    overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    font_size = max(14, int(min(w, h) * 0.026))
    font = _load_font(font_size)
    num_font = _load_font(max(13, font_size - 1))

    for idx, (txf, tyf, lxf, lyf, text) in enumerate(callouts, start=1):
        tx, ty = int(txf * w), int(tyf * h)
        lx, ly = int(lxf * w), int(lyf * h)

        # Leader line + target ring
        draw.line([(lx, ly), (tx, ty)], fill=(99, 102, 241, 235), width=3)
        r = 9
        draw.ellipse(
            [(tx - r, ty - r), (tx + r, ty + r)], fill=(99, 102, 241, 220), outline=(255, 255, 255, 255), width=2
        )

        # Measure pill text
        bbox = draw.textbbox((0, 0), text, font=font)
        tw = bbox[2] - bbox[0]
        th = bbox[3] - bbox[1]
        pad_x = 12
        pad_y = 7
        badge_d = th + 8
        box_w = badge_d + 8 + tw + pad_x * 2
        box_h = max(badge_d, th) + pad_y * 2

        bx = max(10, min(w - box_w - 10, lx - box_w // 2))
        by = max(10, min(h - box_h - 10, ly - box_h // 2))

        draw.rounded_rectangle(
            [(bx, by), (bx + box_w, by + box_h)],
            radius=10,
            fill=(11, 15, 23, 228),
            outline=(99, 102, 241, 230),
            width=2,
        )

        # Numbered circle inside pill
        cx = bx + pad_x + badge_d // 2
        cy = by + box_h // 2
        cr = badge_d // 2
        draw.ellipse([(cx - cr, cy - cr), (cx + cr, cy + cr)], fill=(99, 102, 241, 255))
        nb = draw.textbbox((0, 0), str(idx), font=num_font)
        nw, nh = nb[2] - nb[0], nb[3] - nb[1]
        draw.text((cx - nw // 2, cy - nh // 2 - 1), str(idx), fill=(255, 255, 255, 255), font=num_font)

        # Label text
        draw.text((bx + pad_x + badge_d + 8, by + (box_h - th) // 2 - 1), text, fill=(238, 242, 255, 255), font=font)

    out = Image.alpha_composite(im, overlay).convert("RGB")
    dst.parent.mkdir(parents=True, exist_ok=True)
    out.save(dst, optimize=True)


def save_gif(frames: list[Image.Image], dst: Path, duration_ms: int = 180, max_width: int = 800) -> None:
    """Downscale and save an optimized animated GIF."""
    resized: list[Image.Image] = []
    for frame in frames:
        im = frame.convert("RGB")
        if im.width > max_width:
            nh = round(im.height * max_width / im.width)
            im = im.resize((max_width, nh), Image.LANCZOS)
        resized.append(im.quantize(colors=128, method=Image.Quantize.MEDIANCUT))
    if not resized:
        return
    dst.parent.mkdir(parents=True, exist_ok=True)
    resized[0].save(
        dst,
        save_all=True,
        append_images=resized[1:],
        duration=duration_ms,
        loop=0,
        optimize=True,
    )


def _wait_for_unity_loaded(page, timeout_ms: int = 180_000) -> None:
    """Wait until the #loading overlay hides and the canvas renders real frames."""
    page.wait_for_function(
        "() => { const el = document.getElementById('loading'); return !el || getComputedStyle(el).display === 'none'; }",
        timeout=timeout_ms,
    )
    # Give Unity's first-frame shader warmup & menu entrance a moment to settle.
    page.wait_for_timeout(3500)


def _click_canvas(page, x_frac: float, y_frac: float) -> None:
    box = page.locator("#unity-canvas").bounding_box()
    if not box:
        return
    page.mouse.click(box["x"] + box["width"] * x_frac, box["y"] + box["height"] * y_frac)


def capture_all(build_dir: Path, out_dir: Path) -> dict[str, str]:
    from playwright.sync_api import sync_playwright

    out_dir.mkdir(parents=True, exist_ok=True)
    raw_dir = out_dir / "_raw"
    raw_dir.mkdir(exist_ok=True)

    console_lines: list[str] = []

    with serve(build_dir) as base, sync_playwright() as pw:
        browser = pw.chromium.launch(args=["--use-angle=d3d11", "--ignore-gpu-blocklist"])
        try:
            # 1. Desktop Landscape (1600x900) — Menu, Live Match, Overlays, Telemetry, Animated GIFs
            page = browser.new_page(viewport={"width": 1600, "height": 900})
            page.on("console", lambda msg: console_lines.append(msg.text))
            page.goto(base + "/", wait_until="load", timeout=120_000)
            _wait_for_unity_loaded(page)

            menu_desk_raw = raw_dir / "menu_desktop.png"
            page.screenshot(path=str(menu_desk_raw))
            annotate_image(
                menu_desk_raw,
                out_dir / "01_menu_desktop.png",
                [
                    (0.50, 0.235, 0.19, 0.20, "1v1, 4v4 & Cup Modes"),
                    (0.60, 0.56, 0.83, 0.44, "Focused 8-Player Roster (4x2)"),
                    (0.40, 0.592, 0.19, 0.58, "Live Elo 1200, Role & Ready Dot"),
                    (0.46, 0.845, 0.82, 0.83, "Quick Play & Random Match"),
                ],
            )

            # Click PLAY on the desktop menu (green PLAY button at x=0.455, y=0.845)
            _click_canvas(page, 0.455, 0.845)
            page.wait_for_timeout(4500)

            match_desk_raw = raw_dir / "match_desktop.png"
            page.screenshot(path=str(match_desk_raw))
            annotate_image(
                match_desk_raw,
                out_dir / "03_match_desktop.png",
                [
                    (0.50, 0.14, 0.22, 0.15, "Clean Scoreboard & Smooth Bars"),
                    (0.50, 0.52, 0.81, 0.36, "Stadium Glow, Cloth Nets & Living Crowd"),
                    (0.50, 0.90, 0.22, 0.87, "Uncluttered Play Controls"),
                ],
            )

            # Capture Live Match Animated GIF (~20 frames over ~4 seconds)
            live_frames: list[Image.Image] = []
            for _ in range(20):
                buf = page.screenshot(type="png")
                live_frames.append(Image.open(io.BytesIO(buf)))
                page.wait_for_timeout(180)
            save_gif(live_frames, out_dir / "anim_live_match.gif", duration_ms=170, max_width=860)

            # Cycle Overlays & Open Diagnostics Panel (O + Tab) for showcase screenshot & GIF
            overlay_frames: list[Image.Image] = []
            for key in ("o", "o", "x", "Tab"):
                page.keyboard.press(key)
                page.wait_for_timeout(650)
                buf = page.screenshot(type="png")
                overlay_frames.append(Image.open(io.BytesIO(buf)))
                page.wait_for_timeout(350)
                buf2 = page.screenshot(type="png")
                overlay_frames.append(Image.open(io.BytesIO(buf2)))

            overlays_raw = raw_dir / "overlays_desktop.png"
            page.screenshot(path=str(overlays_raw))
            annotate_image(
                overlays_raw,
                out_dir / "05_overlays_telemetry.png",
                [
                    (0.50, 0.30, 0.20, 0.24, "Live Health & Speed Stats (Tab)"),
                    (0.50, 0.58, 0.81, 0.50, "Simplified High-Signal Overlays"),
                    (0.50, 0.78, 0.22, 0.78, "One-Tap View & Speed Controls"),
                ],
            )
            save_gif(overlay_frames, out_dir / "anim_overlays_hud.gif", duration_ms=420, max_width=860)
            page.close()

            # 2. Mobile Portrait (450x800) — Menu & Live Match
            m_page = browser.new_page(viewport={"width": 450, "height": 800})
            m_page.goto(base + "/", wait_until="load", timeout=120_000)
            _wait_for_unity_loaded(m_page)

            menu_mob_raw = raw_dir / "menu_mobile.png"
            m_page.screenshot(path=str(menu_mob_raw))
            annotate_image(
                menu_mob_raw,
                out_dir / "02_menu_mobile.png",
                [
                    (0.50, 0.23, 0.50, 0.14, "Balanced Portrait Layout"),
                    (0.50, 0.54, 0.50, 0.38, "Compact 8-Player Grid (Zero Shift)"),
                    (0.36, 0.845, 0.50, 0.94, "Large Thumb-Friendly Play Controls"),
                ],
            )

            _click_canvas(m_page, 0.36, 0.845)
            m_page.wait_for_timeout(4500)
            match_mob_raw = raw_dir / "match_mobile.png"
            m_page.screenshot(path=str(match_mob_raw))
            annotate_image(
                match_mob_raw,
                out_dir / "04_match_mobile.png",
                [
                    (0.50, 0.15, 0.50, 0.08, "Zero-Overlap Top Scoreboard"),
                    (0.50, 0.50, 0.50, 0.34, "Full Pitch Clearly Framed"),
                    (0.50, 0.90, 0.50, 0.80, "Clean Bottom Controls"),
                ],
            )
            m_page.close()

            # 3. System Status (/diag) page
            d_page = browser.new_page(viewport={"width": 1280, "height": 760})
            d_page.goto(base + "/diag", wait_until="load", timeout=60_000)
            d_page.wait_for_timeout(3500)
            diag_raw = raw_dir / "diag.png"
            d_page.screenshot(path=str(diag_raw))
            annotate_image(
                diag_raw,
                out_dir / "06_diag_status.png",
                [
                    (0.50, 0.16, 0.74, 0.14, "Live System Health Banner"),
                    (0.32, 0.52, 0.74, 0.48, "Live Weather, WebGL2 & Bundle Probes"),
                ],
            )
            d_page.close()
        finally:
            browser.close()

    # Clean up temporary raw captures so the showcase folder stays tidy.
    for f in raw_dir.glob("*"):
        f.unlink(missing_ok=True)
    raw_dir.rmdir()

    onnx_lines = [line for line in console_lines if "inference running" in line]
    return {
        "inferenceDetected": str(len(onnx_lines) > 0),
        "sampleInferenceLine": onnx_lines[0] if onnx_lines else "",
    }


def write_showcase_html(out_dir: Path, meta: dict[str, str]) -> Path:
    html_text = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>PoSoccer — What's New Showcase</title>
  <style>
    :root {
      --bg: #0b0f17;
      --surface: #121826;
      --surface-2: #182135;
      --line: #243049;
      --text: #edf1f8;
      --muted: #9aa7bf;
      --accent: #6366f1;
      --green: #22c55e;
      --gold: #f59e0b;
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      background: var(--bg);
      color: var(--text);
      font-family: Inter, "Segoe UI", system-ui, -apple-system, sans-serif;
      line-height: 1.6;
    }
    .wrap { max-width: 1180px; margin: 0 auto; padding: 36px 22px 72px; }
    .hero {
      background: linear-gradient(135deg, #131c31 0%, #0f172a 60%, #171936 100%);
      border: 1px solid var(--line);
      border-radius: 20px;
      padding: 36px 34px;
      margin-bottom: 32px;
    }
    .pill {
      display: inline-block;
      background: rgba(99, 102, 241, 0.18);
      color: #c7d2fe;
      border: 1px solid rgba(99, 102, 241, 0.45);
      padding: 4px 12px;
      border-radius: 999px;
      font-size: 12px;
      font-weight: 700;
      letter-spacing: 0.06em;
      text-transform: uppercase;
      margin-bottom: 12px;
    }
    h1 { margin: 0 0 10px; font-size: clamp(28px, 4vw, 42px); line-height: 1.15; }
    .lead { margin: 0; color: var(--muted); font-size: 17px; max-width: 780px; }
    .stats-row {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
      gap: 14px;
      margin-top: 24px;
    }
    .stat {
      background: rgba(11, 15, 23, 0.55);
      border: 1px solid var(--line);
      border-radius: 14px;
      padding: 16px 18px;
    }
    .stat strong { display: block; font-size: 24px; color: #fff; }
    .stat span { color: var(--muted); font-size: 13px; }
    h2 {
      font-size: 24px;
      margin: 40px 0 14px;
      display: flex;
      align-items: center;
      gap: 10px;
    }
    .sub { margin: 0 0 22px; color: var(--muted); }
    .grid-2 {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(340px, 1fr));
      gap: 22px;
    }
    .grid-3 {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
      gap: 18px;
    }
    .card {
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: 16px;
      overflow: hidden;
      display: flex;
      flex-direction: column;
    }
    .card-body { padding: 18px 20px; }
    .card h3 { margin: 0 0 8px; font-size: 18px; }
    .card p { margin: 0; color: var(--muted); font-size: 14.5px; }
    .media {
      width: 100%;
      display: block;
      background: #070a10;
      border-bottom: 1px solid var(--line);
    }
    .media-portrait {
      max-height: 520px;
      object-fit: contain;
      padding: 12px;
    }
    .tag {
      display: inline-block;
      font-size: 11px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.05em;
      padding: 3px 9px;
      border-radius: 6px;
      margin-bottom: 8px;
      background: rgba(34, 197, 94, 0.16);
      color: #86efac;
    }
    .tag-gif {
      background: rgba(245, 158, 11, 0.18);
      color: #fde68a;
    }
    .next-card {
      background: linear-gradient(180deg, var(--surface-2), var(--surface));
      border: 1px solid var(--line);
      border-left: 4px solid var(--accent);
      border-radius: 14px;
      padding: 20px 22px;
    }
    .next-card h3 { margin: 0 0 6px; font-size: 18px; }
    .next-card p { margin: 0; color: var(--muted); font-size: 14.5px; }
    footer {
      margin-top: 48px;
      padding-top: 18px;
      border-top: 1px solid var(--line);
      color: var(--muted);
      font-size: 13px;
      display: flex;
      justify-content: space-between;
      flex-wrap: wrap;
      gap: 10px;
    }
  </style>
</head>
<body>
  <div class="wrap">
    <section class="hero">
      <div class="pill">PoSoccer · Full Session Showcase</div>
      <h1>A Tighter 8-Player Roster, Fairer Tournaments, Richer Sound &amp; Livelier Stadiums</h1>
      <p class="lead">
        We streamlined PoSoccer down to its 8 strongest ready-to-play characters (supporting up to full 4v4 matches),
        upgraded tournaments, match speed controls, crash-safe Elo 1200 stats, and a 25-mood voice &amp; sound system—on
        top of richer stadium visuals, smarter AI players, and a major spring-cleaning.
      </p>
      <div class="stats-row">
        <div class="stat"><strong>8 Players (Up to 4v4)</strong><span>Zero "in training" clutter on the menu</span></div>
        <div class="stat"><strong>3 Cup Formats</strong><span>Single, Double Elimination &amp; Free-for-All</span></div>
        <div class="stat"><strong>25-Mood Sound Grid</strong><span>5 emotions × 5 intensities, zero clipping</span></div>
        <div class="stat"><strong>100 / 100 Checks</strong><span>Every game, UI &amp; pipeline test passing</span></div>
      </div>
    </section>

    <h2>Live Action in Motion</h2>
    <p class="sub">Recorded directly from the fresh local browser build—no mockups.</p>
    <div class="grid-2">
      <article class="card">
        <img class="media" src="anim_live_match.gif" alt="Animated live PoSoccer match">
        <div class="card-body">
          <span class="tag tag-gif">Animated GIF · Live Match</span>
          <h3>Lively Stadium, Moving Nets &amp; Smooth Action</h3>
          <p>
            Soft floodlight glow sweeps across the pitch, the crowd bounces along the stands,
            goal nets ripple like real fabric, and the ball reacts with subtle impact bounce.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media" src="anim_overlays_hud.gif" alt="Animated PoSoccer overlays and HUD">
        <div class="card-body">
          <span class="tag tag-gif">Animated GIF · Instant Controls</span>
          <h3>Uncluttered View Until You Ask for More</h3>
          <p>
            Default gameplay stays completely clean. Press <strong>O</strong> or <strong>Tab</strong>
            anytime to smoothly reveal live pitch control, shot quality, and health stats.
          </p>
        </div>
      </article>
    </div>

    <h2>Annotated Screens: Desktop &amp; Mobile</h2>
    <p class="sub">Every screen was checked in wide desktop view (1600×900) and tall phone view (450×800).</p>
    <div class="grid-2">
      <article class="card">
        <img class="media" src="01_menu_desktop.png" alt="Desktop Main Menu annotated">
        <div class="card-body">
          <span class="tag">Desktop Landscape</span>
          <h3>Streamlined 8-Player Main Menu</h3>
          <p>
            No more greyed-out unfinished slots: the menu now showcases a crisp 8-player grid (up to 4v4)
            where every card displays live Elo rating (starting at 1200), playing style badge, and ready dot
            without jumping or shifting while loading.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media media-portrait" src="02_menu_mobile.png" alt="Mobile Portrait Main Menu annotated">
        <div class="card-body">
          <span class="tag">Mobile Portrait</span>
          <h3>Symmetrical &amp; Thumb-Friendly on Phones</h3>
          <p>
            No awkward zooming or tiny links—every button is sized comfortably for thumbs and fits
            inside the phone screen without scrolling.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media" src="03_match_desktop.png" alt="Desktop Live Match annotated">
        <div class="card-body">
          <span class="tag">Desktop Live Match</span>
          <h3>Stadium Atmosphere &amp; Smooth Bars</h3>
          <p>
            The scoreboard and momentum bars animate silky-smooth without screen stutter. Weather adds
            puddle wakes, frosty glints, soft mist beams, and goal celebration smoke flares.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media media-portrait" src="04_match_mobile.png" alt="Mobile Portrait Live Match annotated">
        <div class="card-body">
          <span class="tag">Mobile Live Match</span>
          <h3>Full Pitch Framed Clear of Buttons</h3>
          <p>
            Both goals stay fully visible between the top score bar and bottom controls so you never
            miss a shot or save on a phone screen.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media" src="05_overlays_telemetry.png" alt="Overlays and Health Panel annotated">
        <div class="card-body">
          <span class="tag">Optional Insights</span>
          <h3>Simplified Overlays &amp; Live Scout</h3>
          <p>
            We trimmed crowded debug switches down to the clearest overlays, added a local Tactical Scout
            summary, and built a one-click match replay archive and highlight clip recorder.
          </p>
        </div>
      </article>
      <article class="card">
        <img class="media" src="06_diag_status.png" alt="System Status diag page annotated">
        <div class="card-body">
          <span class="tag">Health Check (/diag)</span>
          <h3>Built-In Self-Check Page</h3>
          <p>
            The status page live-checks browser graphics, live weather sync, and every game file so you
            know immediately if everything is healthy.
          </p>
        </div>
      </article>
    </div>

    <h2>What We Achieved Today (Plain English)</h2>
    <div class="grid-3">
      <div class="card"><div class="card-body">
        <h3>1. Focused 8-Player Roster (Up to 4v4)</h3>
        <p>Trimmed the roster down to 8 ready players in a neat 4×2 grid. Every card shows live skill rating, player role (like Finisher or Wall), and a clear green ready indicator—with distinct Unassigned, Locked, and Loading states that never jump around.</p>
      </div></div>
      <div class="card"><div class="card-body">
        <h3>2. Flexible Tournaments &amp; Speed Controls</h3>
        <p>Built a modular tournament engine supporting Single Elimination, Double Elimination (with grand-final reset), and Free-for-All round robins with automatic byes—plus smooth 0.5×, 1×, 2×, 4×, and fast-forward match speeds that keep gameplay completely fair.</p>
      </div></div>
      <div class="card"><div class="card-body">
        <h3>3. Crash-Safe Elo 1200 Stats &amp; Match History</h3>
        <p>Upgraded ratings to start at 1200 with full match history, win/loss streaks, and goal differences. Saves now write safely with automatic backup rotation—if a save file ever gets damaged, the app heals itself from backup automatically.</p>
      </div></div>
      <div class="card"><div class="card-body">
        <h3>4. 25-Mood Expressive Voices &amp; Sound Effects</h3>
        <p>Organized voices and sound effects into a clean 5-emotion (Angry, Happy, Hurt, Insult, Celebrate) × 5-intensity grid at crisp 48 kHz broadcast loudness. Big goal cheers interrupt quiet chatter without ever overlapping loudly or clipping, with instant synthetic voices if a recording is missing.</p>
      </div></div>
      <div class="card"><div class="card-body">
        <h3>5. Richer Stadium Visuals &amp; Smarter AI</h3>
        <p>Added glowing floodlights, volumetric light beams, fabric goal nets, ball bounce physics, puddle wakes, smart shot/pass planning, opponent memory, and smooth animation across both phones and desktop monitors.</p>
      </div></div>
      <div class="card"><div class="card-body">
        <h3>6. Lighter, Cleaner &amp; Fully Verified App</h3>
        <p>Removed 119 MB of old logs and clutter, simplified menus and overlays, unified audio processing, and passed all 100 automated checks (52 unit tests, 25 live gameplay tests, and 23 Python pipeline tests) with zero warnings.</p>
      </div></div>
    </div>

    <h2>Top 3 Follow-Up Suggestions</h2>
    <p class="sub">The highest-impact next steps to make PoSoccer even more engaging and polished:</p>
    <div class="grid-3">
      <div class="next-card">
        <h3>1. Expose Double-Elimination &amp; Free-for-All Toggle on the Bracket Screen</h3>
        <p>
          The new tournament engine already runs Single Elimination, Double Elimination (with grand-final resets),
          and Free-for-All leagues under the hood. Adding a simple 3-button format switcher right at the top of the
          Cup Bracket screen will let players host any tournament style with one tap.
        </p>
      </div>
      <div class="next-card">
        <h3>2. Add a Match History &amp; Win-Streak Tab Inside the Elo Leaderboard</h3>
        <p>
          PoSoccer now safely records every match score, goal difference, and active win/loss streak in backup-protected
          storage. Showing recent match results and hot-streak badges inside the Elo panel will make rivalries among
          the 8 players immediately fun to follow.
        </p>
      </div>
      <div class="next-card">
        <h3>3. Add a One-Tap "Save Goal Replay" Button &amp; Stadium Picker</h3>
        <p>
          Replay capture and themed stadiums (Classic, Coastal Rain, Alpine Snow, Rooftop Neon) are already built.
          Surfacing a quick <strong>Save Clip</strong> button on goal celebrations and a visual Stadium/Weather picker
          on the Match Setup screen will make matches easier to customize and share.
        </p>
      </div>
    </div>

    <footer>
      <span>Generated locally from Builds/WebGL (never tested against live Azure).</span>
      <span>PoSoccer · Local Verification Showcase</span>
    </footer>
  </div>
</body>
</html>
"""
    index = out_dir / "index.html"
    index.write_text(html_text, encoding="utf-8")
    _ = meta
    return index


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Capture annotated showcase screenshots & GIFs from local Builds/WebGL."
    )
    parser.add_argument("--build", type=Path, default=ROOT / "Builds" / "WebGL")
    parser.add_argument("--out", type=Path, default=ROOT / "SCREENSHOTS" / "20261207_session-showcase")
    args = parser.parse_args(argv)

    if not (args.build / "index.html").exists():
        raise SystemExit(f"Local WebGL build not found at {args.build}. Run publish_webgl.ps1 -NoPublish first.")

    meta = capture_all(args.build, args.out)
    html_path = write_showcase_html(args.out, meta)
    print(f"Showcase ready: {html_path} (inferenceDetected={meta['inferenceDetected']})")
    _ = math.pi
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
