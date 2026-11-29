"""Render the launch film from the local Vite app at :5173.

Run on Windows with Edge and pip packages pillow, imageio-ffmpeg, and playwright.
All demo API calls are intercepted; account credentials are not required.
"""
import io
import json
import math
import os
import subprocess
from functools import lru_cache
from pathlib import Path

import imageio_ffmpeg
from PIL import Image, ImageDraw, ImageFont
from playwright.sync_api import sync_playwright

MEDIA = Path(__file__).resolve().parents[1] / "public/media"
BASE = "http://127.0.0.1:5173"
REALM = "11111111-1111-1111-1111-111111111111"
TOOL = {"id": "jira", "name": "Create Jira Issue", "isEnabled": True, "category": "PythonScript",
        "description": "Creates a Jira issue for a reviewed test case.",
        "inputSchemaJson": '{"type":"object","properties":{"summary":{},"steps":{}}}'}
AGENTS = [
    {"id": "plan", "name": "Requirement Analyst", "role": "QA analyst", "goal": "Identify testable behavior",
     "instructions": "Read {{requirement}}. Extract the expected behavior, validation rules, and missing details. Flag assumptions without inventing requirements.",
     "expectedOutput": "A list of acceptance criteria and open questions.", "toolIds": [], "status": "Active"},
    {"id": "cases", "name": "Test Case Writer", "role": "QA engineer", "goal": "Turn requirements into test cases",
     "instructions": "Write positive, negative, and boundary cases. Include clear steps and expected outcomes.",
     "expectedOutput": "Structured test cases with summary and steps.", "toolIds": [], "status": "Active"},
]


def capture():
    def stub(route):
        request = route.request
        name = request.url.split("/api/v1/")[-1].split("?")[0]
        data = {"realms": [{"id": REALM, "name": "User Realm"}],
                "agents": {"items": AGENTS}, "tools": {"items": [TOOL]},
                "workflows": {"items": []}}.get(name, {})
        if name == "autopilot/draft" and request.method == "POST":
            kind = request.post_data_json["kind"]
            data = {"agents": AGENTS} if kind == "agents" else {
                "name": "From requirements to Jira",
                "description": "Extract criteria, write test cases, and create a Jira issue.",
                "steps": [{"kind": "agent", "id": "plan"}, {"kind": "agent", "id": "cases"},
                          {"kind": "tool", "id": "jira", "input": "agentJson"}]}
            if kind == "tool":
                data = {"name": "Create Jira Issue", "description": "Takes a test case summary and creates a Jira issue.",
                        "inputSchema": {"type": "object", "required": ["summary"],
                                        "properties": {"summary": {"type": "string"}}},
                        "sampleInput": {"summary": "Validate checkout with a saved card"},
                        "requiredSecrets": ["JIRA_API_TOKEN"], "pythonScript": "import json\nimport sys\n\n"
                        "data = json.load(sys.stdin)\n"
                        'token = data.get("secrets", {}).get("JIRA_API_TOKEN")\n'
                        'print(json.dumps({"configured": bool(token)}))\n'}
        route.fulfill(json={"data": data}, headers={"access-control-allow-origin": "*"})

    def snap(box, crop=None):
        image = Image.open(io.BytesIO(box.screenshot(animations="disabled"))).convert("RGB")
        return image.crop(crop) if crop else image

    with sync_playwright() as runner:
        browser = runner.chromium.launch(channel="msedge", args=["--disable-background-networking"])
        login = browser.new_page(viewport={"width": 1200, "height": 900}, device_scale_factor=2, reduced_motion="reduce")
        login.goto(f"{BASE}/login")
        mark = login.get_by_text("Mission Control AI", exact=True).filter(visible=True).locator("../..").locator(":scope > div").first
        logo = snap(mark).resize((66, 66), Image.Resampling.LANCZOS)
        mask = Image.new("L", logo.size)
        ImageDraw.Draw(mask).rounded_rectangle((1, 1, 64, 64), radius=12, fill=255)
        logo.putalpha(mask)
        login.close()
        page = browser.new_page(viewport={"width": 1080, "height": 1010}, device_scale_factor=1.5)
        page.route("**/api/v1/**", stub)
        page.add_init_script(f"""localStorage.setItem('pratspilot.auth', JSON.stringify({{
          accessToken: 'local-film-fixture', roles: ['User'], email: 'demo@example.invalid', displayName: 'Demo'
        }})); localStorage.setItem('pratspilot.realmId', {json.dumps(REALM)});""")
        page.goto(f"{BASE}/autopilot")
        page.get_by_role("heading", name="Build with Autopilot").wait_for()
        page.get_by_label("Number of agents").click()
        page.get_by_role("option", name="2", exact=True).click()
        prompt = page.get_by_role("textbox", name="What should it do?")
        prompt.fill("Turn a checkout requirement into test cases.\nUse one agent to extract criteria and another to write the cases.")
        brief = snap(page.get_by_role("group", name="Artifact type").locator(".."))
        page.get_by_role("button", name="Generate draft").click()
        review = page.get_by_role("heading", name="Review draft")
        review.wait_for()
        draft = snap(review.locator(".."))
        draft = draft.crop((0, 0, draft.width, 655))
        page.get_by_role("button", name="Python tool", exact=True).click()
        prompt.fill("Draft a Python tool that can create a Jira issue from a test case summary.")
        page.get_by_role("button", name="Generate draft").click()
        code = page.get_by_text("Python input and secrets", exact=True)
        code.wait_for()
        tool = snap(code.locator(".."))
        page.get_by_role("button", name="Workflow", exact=True).click()
        page.get_by_role("checkbox", name="Include tool steps").check()
        prompt.fill("Turn a checkout requirement into test cases and upload them to Jira.")
        page.get_by_role("button", name="Generate draft").click()
        page.get_by_text("3. Tool: Create Jira Issue", exact=True).wait_for()
        workflow = snap(review.locator(".."))
        browser.close()
        return logo, [brief, draft, tool, workflow]


W, H, FPS = 1280, 720, 30
BG, TEXT, MUTED, GREEN, RULE = "#090d13", "#f4f7fb", "#a6b4c2", "#bbfa86", "#344351"
FONT_ROOT = Path(os.environ["WINDIR"]) / "Fonts"


@lru_cache
def font(size, style="body"):
    return ImageFont.truetype(str(FONT_ROOT / {"body": "segoeui.ttf", "bold": "seguisb.ttf",
                                               "display": "seguibl.ttf", "mono": "consola.ttf"}[style]), size)


def ease(progress):
    return 1 - (1 - min(1, max(0, progress))) ** 3


def text(draw, xy, value, size, color=TEXT, style="body", anchor=None):
    draw.text(xy, value, fill=color, font=font(size, style), anchor=anchor)


def base():
    frame = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(frame)
    for x in range(24, W, 44):
        for y in range(24, H, 44):
            d.point((x, y), fill="#222e3b")
    return frame


def opening(t, logo, end=False):
    frame = base()
    draw = ImageDraw.Draw(frame)
    p = ease(t / 0.75)
    for i, (start, finish) in enumerate(((475, 594), (514, 580), (488, 596), (510, 570))):
        reach = ease((t - 0.08 * i) / 1.4)
        y = 140 + 14 * i
        end_x = start + (finish - start) * reach
        points = [(start, y), (start + 18 * reach, y + 14 * reach), (end_x, y + 14 * reach)]
        draw.line(points, fill=RULE, width=2)
        for px, py in [points[-1], (1280 - end_x, y + 14 * reach)]:
            draw.rectangle((px - 2, py - 2, px + 2, py + 2), fill=GREEN)
        draw.line([(1280 - x, yy) for x, yy in points], fill=RULE, width=2)
    frame.paste(logo, (607, 130 + round(10 * (1 - p))), logo)
    draw.line((W / 2 - 74 * p, 227, W / 2 + 74 * p, 227), fill=GREEN, width=2)
    text(draw, (640, 271), "PRATSPILOT  /  MISSION CONTROL AI", 19, GREEN, "mono", "mm")
    text(draw, (640, 361 + 17 * (1 - p)), "Autopilot", 111, TEXT, "display", "mm")
    text(draw, (640, 451), "Your brief. A workflow." if end else "Build from a brief.", 34, MUTED, "bold", "mm")
    if end:
        text(draw, (640, 588), "AGENTS     /     PYTHON TOOLS     /     WORKFLOWS", 19, GREEN, "mono", "mm")
    return frame


def panel(image, max_width, max_height, width_ratio=1):
    scale = min(max_width / image.width, max_height / image.height)
    scale *= width_ratio
    return image.resize((round(image.width * scale), round(image.height * scale)), Image.Resampling.LANCZOS)


def chapter(i, t, assets):
    frame = base()
    draw = ImageDraw.Draw(frame)
    p = ease(t / 0.75)
    text(draw, (62, 55), "PRATSPILOT  /  AUTOPILOT", 20, GREEN, "mono")
    draw.line((62, 101, 1218, 101), fill=RULE)
    title, label, lines = [
        (("Give it", "a brief."), "01 / DEFINE",
         ("Choose what to build.", "Describe the job in plain English.")),
        (("Make it", "yours."), "02 / REVIEW",
         ("Edit each agent's role, goal,", "instructions, and expected output.")),
        (("Draft a", "Python tool."), "03 / EXTEND",
         ("Inspect the code and input.", "Keep credentials in Secrets JSON.")),
        (("Connect", "the steps."), "04 / COMPOSE",
         ("Put agents and tools in order.", "Review before you save.")),
    ][i]
    shift = round(18 * (1 - p))
    text(draw, (62, 168 + shift), label, 23, GREEN, "mono")
    for line, value in enumerate(title):
        text(draw, (60, 215 + line * 78 + shift), value, 67, TEXT, "display")
    for line, value in enumerate(lines):
        text(draw, (65, 423 + line * 34 + shift), value, 25, MUTED)
    x = 493 + round(32 * (1 - p))
    y, panel_width, panel_height = 146, 725, 414
    draw.rounded_rectangle((x, y, x + panel_width, y + panel_height), radius=8, fill="#101720", outline=RULE, width=2)
    for j, shade in enumerate(("#bbfa86", "#6692fb", "#e4bca1")):
        draw.rounded_rectangle((x + 19 + 13*j, y + 18, x + 26 + 13*j, y + 25), radius=2, fill=shade)
    text(draw, (x + panel_width / 2, y + 22), "Build with Autopilot", 19, MUTED, "bold", "mm")
    draw.line((x + 1, y + 45, x + panel_width - 2, y + 45), fill=RULE)
    image = assets[i]
    frame.paste(image, (x + (panel_width - image.width) // 2, y + 46 + (panel_height - 46 - image.height) // 2))
    for j, name in enumerate(("DEFINE", "REVIEW", "EXTEND", "COMPOSE")):
        bar_x = 62 + 294*j
        draw.line((bar_x, 622, bar_x + 274, 622), fill=RULE, width=2)
        if j <= i:
            amount = ease(t / 4.25) if i == j else 1
            draw.line((bar_x, 622, bar_x + 274 * amount, 622), fill=GREEN, width=2)
        text(draw, (bar_x, 643), f"0{j + 1}  {name}", 18, GREEN if i == j else MUTED, "mono")
    return frame


def render(logo, screens):
    panels = [panel(img, 696, 352) for img in screens]
    shots = [(3.4, lambda t: opening(t, logo)), *[(4.45, lambda t, i=i: chapter(i, t, panels)) for i in range(4)],
             (1.9, lambda t: opening(t, logo, end=True))]
    opening(1, logo).save(MEDIA / "autopilot-intro.jpg", quality=90, optimize=True)
    chapter(0, 1.8, panels).save(MEDIA / "autopilot-film.jpg", quality=89, optimize=True)
    command = [imageio_ffmpeg.get_ffmpeg_exe(), "-hide_banner", "-loglevel", "error", "-y",
               "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-",
               "-an", "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
               "-movflags", "+faststart", str(MEDIA / "autopilot-film.mp4")]
    with subprocess.Popen(command, stdin=subprocess.PIPE) as encoder:
        prior = None
        for duration, shot in shots:
            for n in range(math.ceil(duration * FPS)):
                frame = shot(n / FPS)
                if prior and n < 8:
                    frame = Image.blend(prior, frame, ease((n + 1) / 8))
                encoder.stdin.write(frame.tobytes())
            prior = frame
        encoder.stdin.close()
        if encoder.wait():
            raise RuntimeError("Video encoding failed")


if __name__ == "__main__":
    render(*capture())
