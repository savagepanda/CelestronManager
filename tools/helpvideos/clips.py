"""The help clips and pictures, one function each. Films them against a running OpenGoTo server on the simulator and
writes them into docs/help.

    python clips.py                      every clip and picture
    python clips.py goto,align           just the ones named (comma-separated)

See README.md for the server to film against. The telescope's state lives in the server, not the browser, so every
clip first puts it in the state it starts from (connected or not, aligned or not), off camera.

After recording, raise MEDIA_VERSION in docs/help/help.js so browsers stop serving the old files.
"""
import io, json, os, pathlib, sys, time
from playwright.sync_api import sync_playwright
from recorder import Clip, VIEW_W, VIEW_H, DPR, PHONE_VIEW, PHONE_OUT, ease

ROOT = pathlib.Path(__file__).resolve().parents[2]
SITE = os.environ.get('SITE', 'http://localhost:18744').rstrip('/')
DATA = pathlib.Path(os.environ['DATA']) if os.environ.get('DATA') else None
OUT = ROOT / 'docs' / 'help' / 'media'
IMG = ROOT / 'docs' / 'help' / 'img'
RIG = 'main'


def _keys():
    """The telescope's key and the admin key: from KEY / ADMIN_KEY, or read from the server's data folder (DATA)."""
    key, admin = os.environ.get('KEY'), os.environ.get('ADMIN_KEY')
    if DATA and not key:
        key = json.loads((DATA / 'rigs' / RIG / 'settings.json').read_text(encoding='utf-8-sig'))['PhoneKey']
    if DATA and not admin:
        admin = json.loads((DATA / 'server.json').read_text(encoding='utf-8-sig'))['AdminKey']
    if not key:
        sys.exit('Set DATA to the demo server\'s data folder (or KEY and ADMIN_KEY).')
    return key, admin


KEY, ADMIN_KEY = _keys()
DESK_URL = f'{SITE}/r/{RIG}/#k={KEY}'
PHONE_URL = f'{SITE}/r/{RIG}/phone#k={KEY}'
VEGA = 'HR 7001'
# The app's messages pop up at the bottom middle, where the caption is: lift them above it while filming.
FILM_CSS = '#toast { bottom: 84px !important; }'


def serve_local_media(route):
    local = OUT / route.request.url.split('/help/media/', 1)[1].split('?', 1)[0]
    if local.is_file():
        route.fulfill(path=str(local))
    else:
        route.continue_()


def new_page(browser, view=(VIEW_W, VIEW_H), phone=False):
    ctx = browser.new_context(viewport={'width': view[0], 'height': view[1]}, device_scale_factor=DPR,
                              is_mobile=phone, has_touch=phone, reduced_motion='no-preference',
                              ignore_https_errors=True)
    page = ctx.new_page()
    page.on('dialog', lambda dialog: dialog.accept())
    page.route('**/help/media/*', serve_local_media)
    return ctx, page


def open_desk(browser):
    """The browser UI in a fresh browser (default view options, no drawer), once it has its first state."""
    ctx, page = new_page(browser)
    page.goto(DESK_URL)
    page.wait_for_function('() => typeof S !== "undefined" && S !== null', timeout=30000)
    page.add_style_tag(content=FILM_CSS)
    page.wait_for_timeout(2500)  # the sky's first frames, map tiles
    return ctx, page


# ── the telescope's state, set off camera ───────────────────────────────────────────────────────────────

def state(page, expr):
    return page.evaluate(f'() => {expr}')


def wait_for(page, expr, seconds=30):
    page.wait_for_function(f'() => {expr}', timeout=seconds * 1000)


def answer_prompts(page, yes=False):
    page.evaluate('yes => Promise.all((S.prompts || []).map(p => api("prompt", {id: p.id, yes})))', yes)
    page.wait_for_timeout(400)


def aligned(page):
    return not state(page, 'S.telescope.alignmentInfo').startswith('Not aligned')


def steer(page, alt, az, tol=0.4):
    """Holds the arrow buttons (as the page does) until the motors point within `tol` degrees of alt/az: fast while
    far, slower for the last few degrees."""
    rate = None
    for _ in range(1500):
        a, z = state(page, '[S.telescope.altDeg, S.telescope.azDeg]')
        da, dz = alt - a, (az - z + 540) % 360 - 180
        want = 9 if max(abs(da), abs(dz)) > 4 else 5
        if want != rate:
            page.evaluate('r => { stopMove("alt"); stopMove("az"); return setValues({slewRate: r}); }', want)
            rate = want
        done = page.evaluate('''([da, dz, tol]) => {
            for (const [axis, d] of [["alt", da], ["az", dz]]) {
                const dir = Math.abs(d) > tol ? Math.sign(d) : 0;
                if (held[axis] && held[axis].dir !== dir) stopMove(axis);
                if (dir && !held[axis]) startMove(axis, dir);
            }
            return !held.alt && !held.az;
        }''', [da, dz, tol])
        if done:
            break
        page.wait_for_timeout(30)
    page.evaluate('() => { stopMove("alt"); stopMove("az"); return setValues({slewRate: 9}); }')
    page.wait_for_timeout(800)


def select(page, object_id):
    page.evaluate('id => pickObject(id)', object_id)
    wait_for(page, f'S.selected && S.selected.id === {json.dumps(object_id)}')


def ensure(page, connected=True, align=None, kind='SimulatorAux'):
    """Puts the telescope in the state a clip starts from: connected (to the simulator) or not, aligned on Vega or
    not (None leaves the alignment as it is), not following anything, day mode, nothing selected."""
    answer_prompts(page)
    page.evaluate('() => setValues({nightMode: false, slewRate: 9})')
    if state(page, 'S.telescope.following'):
        page.evaluate('() => api("desk/follow/stop", {})')
    page.evaluate('() => api("stop", {})')
    if state(page, 'S.telescope.connected') and (not connected or state(page, 'S.connection.kind') != kind):
        page.evaluate('() => command("disconnect")')
        wait_for(page, '!S.telescope.connected')
    page.evaluate('k => setValues({connection: k})', kind)
    if connected and not state(page, 'S.telescope.connected'):
        page.evaluate('() => command("connect")')
        wait_for(page, 'S.telescope.connected && !S.telescope.busy')
    if connected and align is False and aligned(page):
        page.evaluate('() => command("clearAlignment")')
        wait_for(page, 'S.telescope.alignmentInfo.startsWith("Not aligned")')
    if connected and align and not aligned(page):
        select(page, VEGA)
        steer(page, *state(page, '[S.selected.altDeg, S.selected.azDeg]'))
        page.evaluate('() => command("sync")')
        wait_for(page, 'S.prompts.length > 0')
        answer_prompts(page, yes=True)
        wait_for(page, '!S.telescope.alignmentInfo.startsWith("Not aligned")')
    page.evaluate('() => command("clearSelection")')
    page.evaluate('() => { closeFlyouts(); showPage(null); }')
    page.wait_for_timeout(1200)


# ── filming helpers ─────────────────────────────────────────────────────────────────────────────────────

def centre_of(locator):
    b = locator.bounding_box()
    return b['x'] + b['width'] / 2, b['y'] + b['height'] / 2


def type_text(clip, page, text, per=0.07):
    """Types `text` a key at a time, on film."""
    for ch in text:
        page.keyboard.type(ch)
        clip.step(per)


def replace_text(clip, page, locator, text, seconds=0.7):
    """Clicks into a text box, selects what's there and types `text` over it."""
    glide_click(clip, locator, seconds)
    page.keyboard.press('Control+A')
    clip.step(0.2)
    type_text(clip, page, text)


def in_view(clip, locator):
    """Scrolls `locator` into view first, on film, if it is outside the window or its scrolling box."""
    hidden = locator.evaluate('''e => {
        const r = e.getBoundingClientRect();
        let box = e.parentElement;
        while (box && !(box.scrollHeight > box.clientHeight && /(auto|scroll)/.test(getComputedStyle(box).overflowY)))
            box = box.parentElement;
        const b = box ? box.getBoundingClientRect() : {top: 0, bottom: innerHeight};
        return r.top < b.top || r.bottom > Math.min(b.bottom, innerHeight);
    }''')
    if hidden:
        scroll_into_view(clip, clip.page, locator, top=min(300, clip.page.viewport_size['height'] // 3))


def glide_click(clip, target, seconds=0.8, settle=0.35):
    """Moves the cursor onto `target` (a locator or a point) and clicks it, scrolling it into view first."""
    if hasattr(target, 'bounding_box'):
        in_view(clip, target)
        target = centre_of(target)
    clip.glide(target, seconds)
    clip.click(settle)


def press_until(clip, target, done, most=6.0, glide=0.7):
    """Moves onto `target` and holds the button down until done() is true (checked every frame), at most `most` s."""
    in_view(clip, target)
    clip.glide(centre_of(target), glide)
    page = clip.page
    clip.pressed = True
    clip.ripple = (*clip.cursor, clip.t)
    page.mouse.down()
    t0 = clip.t
    while clip.t - t0 < most and not done():
        clip.step(1 / 30)
    page.mouse.up()
    clip.pressed = False
    clip.step(0.3)


def scroll_into_view(clip, page, locator, top=120, seconds=0.9):
    """Scrolls `locator`'s scrolling box (or the window) so it sits `top` pixels below that box's top, eased."""
    handle = locator.element_handle()
    box, start, end = page.evaluate('''([e, top]) => {
        let box = e.parentElement;
        while (box && !(box.scrollHeight > box.clientHeight && /(auto|scroll)/.test(getComputedStyle(box).overflowY)))
            box = box.parentElement;
        const scroller = box || document.scrollingElement;
        const boxTop = box ? box.getBoundingClientRect().top : 0;
        window.__scroller = scroller;
        const end = Math.max(0, Math.min(scroller.scrollHeight - scroller.clientHeight,
            scroller.scrollTop + e.getBoundingClientRect().top - boxTop - top));
        return [!!box, scroller.scrollTop, end];
    }''', [handle, top])
    clip.step(seconds, lambda k: page.evaluate('y => window.__scroller.scrollTop = y', start + (end - start) * ease(k)))


def wheel(clip, at, total, seconds=1.0):
    """Turns the mouse wheel over `at` (negative zooms in), spread over `seconds`."""
    clip.glide(at, 0.6)
    n = max(1, round(seconds * 30))
    clip.step(seconds, lambda k: clip.page.mouse.wheel(0, total / n))


def start(page, name, out=None):
    # A message left over from setting up would sit in the first seconds.
    page.evaluate('() => { const t = document.getElementById("toast"); if (t) t.hidden = true; }')
    c = Clip(page, name, **({'out': out} if out else {}))
    w, h = page.viewport_size['width'], page.viewport_size['height']
    c.show_cursor((w - 170, h - 150) if w > 600 else (w - 70, h - 260))
    return c


def finish(ctx, c, poster_at=None):
    c.say(None)
    c.hold(0.6)
    c.encode(OUT, poster_at=poster_at)
    ctx.close()


def still(page, name, quality=82):
    """A picture for an article: the page as it is now, as docs/help/img/<name>.webp."""
    from PIL import Image
    page.wait_for_timeout(300)
    img = Image.open(io.BytesIO(page.screenshot(type='png')))
    IMG.mkdir(parents=True, exist_ok=True)
    path = IMG / f'{name}.webp'
    img.save(path, 'WEBP', quality=quality, method=6)
    print(f'{name}: picture {img.width}x{img.height}, {path.stat().st_size / 1e3:.0f} KB')


# ── clips ───────────────────────────────────────────────────────────────────────────────────────────────

CLIPS = {}


def clip(fn):
    CLIPS[fn.__name__.replace('_', '-')] = fn
    return fn


@clip
def location(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True)
    c = start(page, 'location')

    c.say('Everything depends on where you are: ☰ → Settings')
    c.hold(0.8)
    glide_click(c, page.locator('#menuBtn'), 0.9)
    c.live(0.4)
    glide_click(c, page.locator('#menuFly button', has_text='Settings'), 0.7)
    c.live(0.8)

    c.say('Latitude: degrees north')
    replace_text(c, page, page.locator('#sLat'), '34.1184')
    c.hold(0.5)
    c.say('Longitude is east-positive: negative in the Americas')
    replace_text(c, page, page.locator('#sLon'), '-118.3004')
    c.hold(0.9)

    c.say('Save settings')
    glide_click(c, page.locator('#saveSettings'), 0.8)
    c.live(1.2)

    c.say('Or drag the blue dot on the map, then Set location')
    c.glide(centre_of(page.locator('#map')), 1.0)
    c.hold(1.6)
    finish(ctx, c, poster_at=4.0)


@clip
def connect(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=False, kind='WifiAux')
    c = start(page, 'connect')

    c.say('Open the connection drop-down at the far left')
    c.hold(0.8)
    glide_click(c, page.locator('#connBtn'), 1.0)
    c.live(0.6)

    c.say('Choose how the computer talks to the mount')
    glide_click(c, page.locator('#cKind'), 0.8)
    page.select_option('#cKind', 'SimulatorAux')
    c.live(1.0)
    c.say('The simulator moves like a real Evolution: good for learning')
    c.hold(1.6)

    c.say('Connect: the dot turns green')
    glide_click(c, page.locator('#cConnect'), 0.8)
    c.live(1.8)
    glide_click(c, page.locator('#connBtn'), 0.8)
    c.live(0.4)
    c.say('The telescope panel shows where it points')
    c.glide(centre_of(page.locator('#tAlt')), 0.9)
    c.hold(1.6)
    finish(ctx, c, poster_at=5.5)


@clip
def align(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=False)
    # The telescope a little to the right of Vega, as if it had been moved there with the arrows.
    select(page, VEGA)
    alt, az = state(page, '[S.selected.altDeg, S.selected.azDeg]')
    steer(page, alt, az + 2.5, tol=0.3)
    page.evaluate('() => { command("clearSelection"); return setValues({slewRate: 5}); }')
    page.wait_for_timeout(800)
    c = start(page, 'align')

    c.say('Alignment lists bright stars well placed now')
    c.hold(0.6)
    glide_click(c, page.locator('.page-btn[data-page=alignment]'), 0.9)
    c.live(1.0)
    c.say('Pick one you can find: the sky view turns to it')
    glide_click(c, page.locator(f'#starsTable tbody tr[data-id="{VEGA}"]'), 0.9)
    c.live(1.6)

    c.say('Centre it in the eyepiece with the arrows')
    off = '(S.selected.azDeg - S.telescope.azDeg + 540) % 360 - 180'
    dz = state(page, off)
    arrow = page.locator('#pad .pad[data-axis=az][data-dir="%d"]' % (1 if dz > 0 else -1))
    # Let go a little before it gets there: the motors take a moment to stop.
    press_until(c, arrow, lambda: abs(state(page, off)) < 0.35 or (state(page, off) > 0) != (dz > 0))
    c.live(0.8)

    c.say('Then Align on selected, and confirm')
    glide_click(c, page.locator('#alignSelected'), 0.9)
    page.wait_for_selector('#modal:not([hidden])')
    c.live(0.8)
    glide_click(c, page.locator('#mButtons button', has_text='Yes'), 0.8)
    c.live(1.0)
    c.say('One star starts GoTo; two or three make it accurate')
    c.glide(centre_of(page.locator('#alignInfo')), 0.9)
    c.hold(2.0)
    finish(ctx, c, poster_at=9.0)


@clip
def goto(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=True)
    select(page, VEGA)  # start from Vega, so the slew to M 13 is short
    if state(page, 'S.telescope.altDeg') is not None:
        page.evaluate('() => command("goto")')
        page.wait_for_timeout(500)
        answer_prompts(page, yes=True)
        wait_for(page, '!S.telescope.slewing', 60)
    page.evaluate('() => { command("clearSelection"); sky.lookAtObject("HR 7001"); }')
    page.wait_for_timeout(1500)
    c = start(page, 'goto')

    c.say('Type in the search box: a catalogue number, a star, a planet, a name')
    c.hold(0.6)
    glide_click(c, page.locator('#search'), 0.9)
    type_text(c, page, 'M 13', 0.12)
    c.live(0.9)
    c.say('Pick a result: its card shows where it is and when')
    glide_click(c, page.locator('#searchTable tbody tr').first, 0.8)
    c.live(1.6)
    c.say('The dashed line leads from the telescope to it')
    c.glide((640, 470), 1.0)
    c.hold(1.4)

    c.say('GoTo: the telescope slews there, then tracks it')
    glide_click(c, page.locator('#selGoto'), 0.9)
    page.wait_for_timeout(300)
    if state(page, 'S.prompts.length'):
        c.live(0.6)
        glide_click(c, page.locator('#mButtons button.primary'), 0.7)
    c.live(4.5)
    finish(ctx, c, poster_at=6.0)


@clip
def tonight(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=True)
    c = start(page, 'tonight')

    c.say('Tonight: what is well placed now, best first')
    c.hold(0.6)
    glide_click(c, page.locator('.page-btn[data-page=tonight]'), 0.9)
    c.live(2.0)
    c.say('Filters choose what kinds of object and how faint')
    c.glide(centre_of(page.locator('#fMessier')), 1.0)
    c.hold(1.2)
    c.say('Click a row to select it')
    rows = page.locator('#tonightTable tbody tr')
    row = next((r for r in (rows.filter(has_text='Andromeda'), rows.filter(has_text='Galaxy')) if r.count()), rows).first
    glide_click(c, row, 0.9)
    c.live(1.6)
    c.say('…and GoTo on its card')
    glide_click(c, page.locator('#selGoto'), 0.9)
    page.wait_for_timeout(300)
    if state(page, 'S.prompts.length'):
        c.live(0.6)
        glide_click(c, page.locator('#mButtons button.primary'), 0.7)
    c.live(2.5)
    finish(ctx, c, poster_at=3.5)


@clip
def sky_view(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True)
    page.evaluate('() => sky.lookAtObject("HR 7001")')
    page.wait_for_timeout(1500)
    c = start(page, 'sky-view')

    c.say('Drag the sky to look around')
    c.glide((760, 260), 0.9)
    c.drag((560, 300), 1.6)
    c.live(0.5)
    c.say('The wheel zooms')
    wheel(c, (640, 250), -260, 1.2)
    c.live(0.6)
    wheel(c, (640, 250), 260, 1.0)
    c.live(0.4)

    c.say('The time slider shows the sky up to 12 hours ahead or back')
    slider = page.locator('#timeSlider').bounding_box()
    mid = (slider['x'] + slider['width'] / 2, slider['y'] + slider['height'] / 2)
    c.glide(mid, 1.0)
    c.drag((slider['x'] + slider['width'] * 0.85, mid[1]), 2.4)
    c.live(1.4)
    c.say('Now goes back to the present')
    glide_click(c, page.locator('#timeNow'), 0.8)
    c.live(1.2)

    c.say('View chooses what the sky shows')
    glide_click(c, page.locator('#viewBtn'), 0.9)
    c.live(1.6)
    glide_click(c, page.locator('#viewBtn'), 0.6)
    finish(ctx, c, poster_at=2.0)


@clip
def satellites(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=True)
    c = start(page, 'satellites')

    c.say('Satellites: passes in the next 24 hours')
    c.hold(0.6)
    glide_click(c, page.locator('.page-btn[data-page=satellites]'), 0.9)
    c.live(2.0)
    c.say('Visible to the eye: lit by the Sun against a dark sky')
    c.glide(centre_of(page.locator('#satVisible')), 0.9)
    c.hold(1.4)
    # A pass the telescope can follow now (its Follow button, at the right of the table, is enabled).
    row = page.locator('#satTable tbody tr[data-id]').filter(has=page.locator('button[data-follow]:not([disabled])')).first
    if not row.count():
        row = page.locator('#satTable tbody tr[data-id]').first
    c.say('Click a pass: its card shows when and where to look')
    glide_click(c, row.locator('td.sat'), 1.0)
    c.live(1.8)
    if page.locator('#moverFollow:not([disabled])').count():
        c.say('Follow points the telescope where it will appear, waits, then turns with it')
        glide_click(c, page.locator('#moverFollow'), 1.0)
        c.live(3.5)
        c.say('The telescope panel says what it is doing')
        c.glide(centre_of(page.locator('#followText')), 0.9)
        c.live(2.5)
    else:
        c.hold(2.0)
    finish(ctx, c, poster_at=5.0)
    stop_page_follow()


def stop_page_follow():
    """Stops following off camera, so the next clip starts still."""
    import urllib.request
    req = urllib.request.Request(f'{SITE}/r/{RIG}/api/desk/follow/stop', data=b'{}', method='POST',
                                 headers={'X-Key': KEY, 'Content-Type': 'application/json'})
    try:
        urllib.request.urlopen(req, timeout=10).read()
    except Exception as e:
        print('could not stop following:', e)


@clip
def night(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True)
    c = start(page, 'night')

    c.say('Night turns everything dim red, to keep your eyes dark-adapted')
    c.hold(0.8)
    glide_click(c, page.locator('#nightBtn'), 1.0)
    c.night = True
    c.live(1.4)
    glide_click(c, page.locator('.page-btn[data-page=tonight]'), 0.9)
    c.live(2.0)
    c.say('The phone remote and this help have their own Night switch')
    c.hold(2.0)
    c.say('Press Night again for day colours')
    glide_click(c, page.locator('#nightBtn'), 0.9)
    c.night = False
    c.live(1.2)
    finish(ctx, c, poster_at=3.0)
    ctx, page = open_desk(browser)
    page.evaluate('() => setValues({nightMode: false})')
    ctx.close()


@clip
def phone_goto(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=True)
    ctx.close()
    ctx, page = new_page(browser, PHONE_VIEW, phone=True)
    page.goto(PHONE_URL)
    page.wait_for_selector('#startBtn')
    page.wait_for_timeout(1200)
    page.click('#startBtn')
    page.wait_for_timeout(1500)
    c = start(page, 'phone-goto', out=PHONE_OUT)
    c.night = True  # the phone remote is red unless its night setting is turned off

    c.say('Find: search for an object')
    c.hold(0.6)
    glide_click(c, page.locator('#tabs [data-tab=find]'), 0.9)
    c.live(0.6)
    glide_click(c, page.locator('#findInput'), 0.8)
    type_text(c, page, 'Saturn', 0.1)
    c.live(0.9)
    c.say('Tap it to select it')
    glide_click(c, page.locator('#findList .item').first, 0.8)
    c.live(1.4)
    goto_btn = page.locator('button:visible', has_text='GoTo').first
    c.say('GoTo sends the telescope there')
    glide_click(c, goto_btn, 0.9)
    page.wait_for_timeout(300)
    if page.locator('#modal:not([hidden]) #yesBtn:visible').count():
        c.live(0.6)
        glide_click(c, page.locator('#modal #yesBtn:visible').first, 0.7)
    c.live(2.5)
    c.say('The arrows are hold-to-move; STOP stops everything')
    c.glide(centre_of(page.locator('#stop')), 1.0)
    c.hold(1.6)
    finish(ctx, c, poster_at=4.5)


@clip
def server_add(browser):
    ctx, page = new_page(browser)
    page.goto(f'{SITE}/#admin={ADMIN_KEY}')
    page.wait_for_selector('#app:not([hidden])')
    page.wait_for_timeout(800)
    c = start(page, 'server-add')
    c.night = True  # the server page is red, for use outside at a star party

    c.say('The server page: one telescope per owner, each with its own page and key')
    c.hold(1.0)
    glide_click(c, page.locator('#newName'), 0.9)
    type_text(c, page, "Ann's 8SE", 0.08)
    c.say('Add makes its page')
    glide_click(c, page.locator('#add'), 0.8)
    card = page.locator('#rigs .card', has_text="Ann's 8SE")
    card.wait_for()
    c.live(0.6)
    scroll_into_view(c, page, card, top=60)
    c.say("Show the code: the owner scans it to open their telescope's page")
    glide_click(c, card.locator('[data-phone]'), 0.9)
    page.wait_for_selector('#rigs .card .qr svg')
    c.live(1.0)
    c.say('Each owner connects their own mount from that page')
    c.glide(centre_of(card.locator('.qr')), 0.9)
    c.hold(2.0)
    finish(ctx, c, poster_at=7.0)
    # Take it away again, off camera.
    ctx, page = new_page(browser)
    page.goto(f'{SITE}/#admin={ADMIN_KEY}')
    page.wait_for_selector('#app:not([hidden])')
    for b in page.locator('#rigs .card', has_text="Ann's 8SE").locator('[data-remove]').all():
        b.click()
        page.wait_for_timeout(800)
    ctx.close()


# ── pictures ────────────────────────────────────────────────────────────────────────────────────────────

@clip
def pictures(browser):
    ctx, page = open_desk(browser)
    ensure(page, connected=True, align=True)
    page.click('#menuBtn')
    page.click('#menuFly button:has-text("Weather")')
    page.wait_for_timeout(3000)
    still(page, 'weather')
    page.evaluate('() => showPage(null)')
    page.click('#connBtn')
    page.wait_for_selector('#qr svg')
    page.wait_for_timeout(800)
    still(page, 'phone-pairing')
    ctx.close()

    ctx, page = new_page(browser, PHONE_VIEW, phone=True)
    page.goto(PHONE_URL)
    page.wait_for_selector('#startBtn')
    page.wait_for_timeout(1000)
    page.click('#startBtn')
    page.wait_for_timeout(1200)
    page.click('#tabs [data-tab=align]')
    page.wait_for_timeout(2500)
    still(page, 'phone-align')
    ctx.close()


def main():
    names = sys.argv[1].split(',') if len(sys.argv) > 1 else list(CLIPS)
    with sync_playwright() as p:
        browser = p.chromium.launch(channel='msedge', headless=True)
        try:
            for name in names:
                t0 = time.time()
                try:
                    CLIPS[name](browser)
                except Exception:
                    # What the page looked like when the clip gave up, beside the clips (not committed).
                    for i, ctx in enumerate(browser.contexts):
                        for page in ctx.pages:
                            page.screenshot(path=str(pathlib.Path(__file__).parent / f'failed-{name}-{i}.png'))
                    raise
                print(f'  ({time.time() - t0:.0f} s)')
        finally:
            browser.close()


if __name__ == '__main__':
    main()
