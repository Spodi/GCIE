"""Tests the built web app (src/GCIE.Web) in real browsers.

Usage: python3 tests/test_webapp.py <wwwroot> [browser ...]     (default: chromium firefox)

Requires PowerShell 7 (pwsh), which starts the page with src/GCIE.Web/Start-WebApp.ps1, and Playwright:
    pip install playwright
    python3 -m playwright install chromium firefox

GitHub is never asked: the lists of supported ROMs are answered by the test itself.
"""
import hashlib
import io
import os
import pathlib
import re
import signal
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request
import zipfile

from playwright.sync_api import TimeoutError, sync_playwright

TIMEOUT = 60000
root = pathlib.Path(__file__).resolve().parent.parent
failed = 0


def check(condition, name, detail=''):
    global failed
    if not condition:
        failed += 1
    print(('PASS  ' if condition else 'FAIL  ') + name + (f' ({detail})' if detail and not condition else ''), flush=True)


class GitHub:
    """Answers the requests of the page instead of GitHub."""

    def __init__(self, context, sha1):
        self.sha1 = sha1
        self.online = True
        self.requests = []
        context.route('https://api.github.com/**', self.answer)
        context.route('https://raw.githubusercontent.com/**', self.answer)

    def answer(self, route):
        url = route.request.url
        self.requests.append((route.request.method, url, route.request.post_data))
        headers = {'access-control-allow-origin': '*'}
        if not self.online:
            route.fulfill(status=403, headers=headers, body='')
        elif 'api.github.com' in url:
            route.fulfill(json={'tag_name': '1.2.3'}, headers=headers)
        else:
            sha1 = self.sha1 if 'Shipwright' in url else '0' * 40
            route.fulfill(json=[{'name': 'Test ROM', 'sha1': sha1}], headers=headers)


class App:
    def __init__(self, page, url):
        self.page = page
        self.url = url
        self.errors = []
        page.on('pageerror', lambda e: self.errors.append(str(e)))
        page.set_default_timeout(TIMEOUT)

    def start(self):
        self.page.goto(self.url)
        self.page.wait_for_selector('html[data-ready]')

    def open(self, path):
        """Opens a file and waits for the result or an error message, which is returned."""
        self.page.evaluate("document.querySelector('#status').textContent = ''; document.querySelector('#result').hidden = true")
        self.page.set_input_files('#file', path)
        self.page.wait_for_function(
            "!document.querySelector('#result').hidden || document.querySelector('#status.error')?.textContent")
        return self.page.text_content('#status')

    def matches(self):
        """What the check of every ROM says, as soon as all are done."""
        self.page.wait_for_function("[...document.querySelectorAll('.match')].every(m => !m.textContent.startsWith('Checking'))")
        return self.page.locator('.match').all_text_contents()

    def tab(self):
        return self.page.text_content('[role="tab"][aria-selected="true"]')

    def path(self):
        return ' / '.join(self.page.locator('#crumbs li').all_text_contents())

    def names(self):
        return self.page.locator('#list tr .text > :first-child').all_text_contents()

    def click_folder(self, name):
        self.page.locator('#list tr .text > button:first-child', has_text=re.compile(f'^{re.escape(name)}$')).click()

    def save(self, button):
        with self.page.expect_download() as download:
            button.click()
        return download.value.suggested_filename, pathlib.Path(download.value.path()).read_bytes()

    def save_zip(self, button):
        """Returns the name of the ZIP and its content by path. Reading it checks the CRC-32 of every file, too."""
        name, data = self.save(button)
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            return name, {path: archive.read(path) for path in archive.namelist()}


def test(browser, url, images, work):
    image = (images / 'test.gcm').read_bytes()
    # The ROM of Majora's Mask, directly on the disc (see mkimg.py: 4096 bytes, name at 0x20)
    start = image.index(b"ZELDA MAJORA'S MASK") - 0x20
    rom = image[start:start + 4096]

    context = browser.new_context(viewport={'width': 1280, 'height': 900})
    github = GitHub(context, hashlib.sha1(rom).hexdigest())
    page = context.new_page()
    app = App(page, url)
    app.start()
    check(not github.requests, 'Nothing is requested from GitHub when the page is opened')
    check(page.evaluate("document.querySelector('#loading-bar').value") > 0.9 and not page.is_visible('#loading'), 'Loading: progress reported, hidden at the end',
          page.evaluate("document.querySelector('#loading-bar').value"))
    licenses = [page.request.get(url + a.get_attribute('href')) for a in page.locator('footer a[href^="licenses/"]').all()]
    check(len(licenses) == 3 and all(r.ok and len(r.text()) > 500 for r in licenses), 'License texts available', [r.status for r in licenses])

    # --- ROMs ---
    error = app.open(images / 'test.gcm')
    check(not error and page.text_content('#title') == 'T\u00c9ST DISC', 'Image opened, title with an accent', error)
    check(app.tab() == 'ROMs (3)', 'Starts with the ROMs', app.tab())
    matches = app.matches()
    check(sum(m == 'Supported by SoH 1.2.3, Test ROM' for m in matches) == 1
          and sum(m == 'Not in any list of supported ROMs' for m in matches) == 2, 'ROMs checked', matches)
    check(len(github.requests) == 4, 'Lists downloaded once for all ROMs', github.requests)
    check(all(method == 'GET' and not data for method, _, data in github.requests), 'Nothing is sent to GitHub')
    name, data = app.save(page.locator('.rom', has_text='MAJORA').locator('button'))
    check(name.endswith('.z64') and data == rom, 'ROM saved without changes', name)

    # --- Explorer ---
    page.click('#tab-explorer')
    check(app.names() == ['tgc', '\u30d5\u30a1\u30a4\u30eb', 'opening.bnr', 'zelda2e.n64'],
          'Explorer: content of the disc, folders first, Shift-JIS name', app.names())
    app.click_folder('tgc')
    check('Not readable as TGC' in page.text_content('#list tr:has-text("broken.tgc")'), 'Explorer: reason why a .tgc is not readable')
    app.click_folder('Nested.TGC')
    check(page.get_attribute('#list tr:has-text("x.txt") .tool', 'title') == 'Save x.txt', 'Explorer: tooltip of the icon to save a file')
    app.click_folder('deep.tgc')
    check(app.path() == 'test.gcm / tgc / Nested.TGC / deep.tgc' and app.names() == ['urazlp_f.n64'], 'Explorer: nested TGC', app.path())
    check(page.text_content('#tree [aria-selected="true"] > .node').strip() == 'deep.tgc', 'Explorer: folder selected in the tree')
    page.go_back()
    page.wait_for_function("document.querySelectorAll('#crumbs li').length === 3")
    check(app.path() == 'test.gcm / tgc / Nested.TGC', 'Explorer: back button of the browser', app.path())
    name, data = app.save(page.locator('#list tr', has_text='x.txt').locator('.tool'))
    check(name == 'x.txt' and data == b'hello', 'Explorer: file from a TGC saved', name)
    page.fill('#search', '*.TXT')
    check(app.names() == ['x.txt', '\u65e5\u672c\u8a9e.txt'], 'Explorer: search with a wildcard', app.names())
    paths = page.locator('#list .path').all_text_contents()
    check(paths == ['/tgc/Nested.TGC', '/\u30d5\u30a1\u30a4\u30eb'], 'Explorer: path of the results', paths)
    page.click('#list .path >> nth=0')
    check(app.path() == 'test.gcm / tgc / Nested.TGC' and page.input_value('#search') == '', 'Explorer: from a result to its folder', app.path())
    page.click('#crumbs button >> nth=0')
    page.click('#sort-size')
    check(app.names()[2:] == ['opening.bnr', 'zelda2e.n64'], 'Explorer: sorted by size', app.names())
    name, data = app.save(page.locator('#list tr', has_text='zelda2e').locator('.tool'))
    check(name == 'zelda2e.z64' and data == rom, 'Explorer: ROM saved with the extension of its byte order', name)
    page.focus('#tree li[tabindex="0"]')
    for key in ('Home', 'ArrowDown', 'Enter'):
        page.keyboard.press(key)
    check(app.path() == 'test.gcm / tgc', 'Explorer: tree used with the keyboard', app.path())

    # --- Folders as ZIP ---
    page.click('#crumbs button >> nth=0')
    name, files = app.save_zip(page.locator('#zip-folder'))
    check(name == 'test.zip' and sorted(files) == ['opening.bnr', 'tgc/Nested.TGC', 'tgc/broken.tgc', 'tgc/zelda.tgc', 'zelda2e.z64',
                                                   '\u30d5\u30a1\u30a4\u30eb/\u65e5\u672c\u8a9e.txt'], 'ZIP: whole image', (name, list(files)))
    check(files.get('zelda2e.z64') == rom and all(data in image for data in files.values()), 'ZIP: files without changes')
    check(files.get('tgc/zelda.tgc', b'')[:4] == b'\xae\x0f\x38\xa2' and page.is_visible('#container-hint'), 'ZIP: TGC as a file, with a hint')
    name, files = app.save_zip(page.locator('#list tr', has_text='\u30d5\u30a1\u30a4\u30eb').locator('.tool'))
    check(name == '\u30d5\u30a1\u30a4\u30eb.zip' and list(files) == ['\u65e5\u672c\u8a9e.txt'], 'ZIP: folder from the list', (name, list(files)))
    app.click_folder('tgc')
    app.click_folder('Nested.TGC')
    name, files = app.save_zip(page.locator('#zip-folder'))
    check(name == 'Nested.zip' and sorted(files) == ['deep.tgc', 'x.txt'] and files['x.txt'] == b'hello', 'ZIP: content of a TGC', (name, list(files)))
    app.open(images / 'names.gcm')
    check(not page.is_visible('#container-hint'), 'ZIP: no hint without a TGC')
    _, files = app.save_zip(page.locator('#zip-folder'))
    check(files == {'empty/': b'', 'Same.bin': b'first', 'same (2).bin': b'second', 'what_.txt': b'question', 'nothing.bin': b''},
          'ZIP: names that are not possible on Windows', files)
    app.open(images / 'traversal.gcm')
    _, files = app.save_zip(page.locator('#zip-folder'))
    check(sorted(files) == ['_/TRAVOUT/x.bin', '_/escape.bin', 'ok.bin'], 'ZIP: names can\'t lead out of the folder', list(files))

    # --- Archives (RARC), only read when they are opened ---
    text = b'Text that is repeated. ' * 20 + bytes(1000) + b'end'
    app.open(images / 'archives.gcm')
    check(app.names() == ['arc', 'outer.arc'], 'Archive: folders first', app.names())
    app.click_folder('arc')
    check(page.is_visible('#container-hint') and not page.is_visible('#search-hint'), 'Archive: hint that it can be opened')
    check(page.locator('#tree li').count() == 2, 'Archive: not in the tree before it was opened')
    page.fill('#search', '*.txt')
    check(app.names() == [] and page.is_visible('#search-hint') and not page.is_visible('#container-hint'), 'Archive: content not searched before it was opened, with a hint', app.names())
    page.fill('#search', '')
    for archive in ('plain.arc', 'packed.SZS', 'old.szp'):
        app.click_folder(archive)
        page.wait_for_function("document.querySelectorAll('#crumbs li').length === 3")
        check(app.path() == f'archives.gcm / arc / {archive}' and app.names() == ['empty', 'sub', 'nothing.bin', 'text.txt'],
              f'Archive: {archive} opened', (app.path(), app.names()))
        _, data = app.save(page.locator('#list tr', has_text='text.txt').locator('.tool'))
        check(data == text, f'Archive: file from {archive} saved')
        name, files = app.save_zip(page.locator('#zip-folder'))
        check(name == archive.split('.')[0] + '.zip' and files.get('text.txt') == text and len(files) == 5, f'Archive: content of {archive} as ZIP', (name, list(files)))
        page.click('#crumbs button >> nth=1')
    check(page.locator('#tree li').count() >= 5 and page.text_content('#tree [aria-selected="true"] > .node').strip() == 'arc',
          'Archive: in the tree after it was opened')
    app.click_folder('other.arc')
    page.wait_for_selector('#list .note')
    check('Could not be opened. This is not a RARC archive.' in page.text_content('#list tr:has-text("other.arc")')
          and app.path() == 'archives.gcm / arc', 'Archive: hint if a file only has the extension', page.text_content('#list'))
    _, files = app.save_zip(page.locator('#zip-folder'))
    check(sorted(files) == ['old.szp', 'other.arc', 'packed.SZS', 'plain.arc'] and files['packed.SZS'][:4] == b'Yaz0', 'Archive: as a file in the ZIP of its folder', list(files))
    page.click('#crumbs button >> nth=0')
    app.click_folder('arc')
    app.click_folder('plain.arc')
    app.click_folder('sub')
    check('Compressed with Yaz0' in page.text_content('#list tr:has-text("packed.bin")'), 'Archive: file that is compressed on its own', page.text_content('#list'))
    page.click('#crumbs button >> nth=0')
    app.click_folder('outer.arc')
    page.wait_for_function("document.querySelectorAll('#crumbs li').length === 2")
    app.click_folder('inner.szs')
    page.wait_for_function("document.querySelectorAll('#crumbs li').length === 3")
    app.click_folder('sub')
    check(app.path() == 'archives.gcm / outer.arc / inner.szs / sub', 'Archive: inside of another one', app.path())
    page.go_back()
    page.go_back()
    page.wait_for_function("document.querySelectorAll('#crumbs li').length === 2")
    check(app.names() == ['inner.szs', 'note.txt'], 'Archive: back button of the browser', app.names())
    page.fill('#search', '*.txt')
    check(sorted(app.names()) == ['note.txt'] + ['text.txt'] * 4, 'Archive: content searched after it was opened', app.names())

    # A single archive, recognized by its content
    for archive in ('plain.arc', 'packed.szs', 'packed.szp'):
        renamed = work / f'{archive}.bin'
        renamed.write_bytes((images / archive).read_bytes())
        error = app.open(renamed)
        check(not error and page.text_content('#kind') == 'RARC archive' and app.names() == ['empty', 'sub', 'nothing.bin', 'text.txt'],
              f'Single archive: {archive}', (error, app.names()))
        check(not page.is_visible('#tabs') and page.is_visible('#explorer'), f'Single archive: only the explorer for {archive}')
        app.click_folder('sub')
        page.go_back()
        page.wait_for_function("document.querySelectorAll('#crumbs li').length === 1")
        _, data = app.save(page.locator('#list tr', has_text='text.txt').locator('.tool'))
        check(data == text, f'Single archive: file from {archive} saved')

    # --- Compressed images: everything has to be decompressed by .NET ---
    app.open(images / 'test.gcm')
    page.click('#tab-explorer')
    _, expected = app.save_zip(page.locator('#zip-folder'))
    for kind in ('CISO', 'GCZ', 'RVZ'):
        error = app.open(images / f'test.{kind.lower()}')
        check(not error and page.text_content('#kind') == f'GameCube disc image ({kind})' and page.text_content('#title') == 'T\u00c9ST DISC',
              f'{kind}: opened', (error, page.text_content('#kind')))
        result = app.matches()
        check(sum(m == 'Supported by SoH 1.2.3, Test ROM' for m in result) == 1 and len(result) == 3, f'{kind}: ROMs checked', result)
        name, data = app.save(page.locator('.rom', has_text='MAJORA').locator('button'))
        check(name.endswith('.z64') and data == rom, f'{kind}: ROM saved', name)
        page.click('#tab-explorer')
        _, data = app.save(page.locator('#list tr', has_text='zelda2e').locator('.tool'))
        check(data == rom and page.text_content('#zip-text') == '' and not page.is_visible('#zip-cancel'), f'{kind}: file saved', page.text_content('#zip-text'))
        name, files = app.save_zip(page.locator('#zip-folder'))
        check(name == 'test.zip' and files == expected, f'{kind}: whole image as ZIP', (name, list(files)))
        check(page.locator('#list .tool:disabled').count() == 0 and page.is_enabled('#zip-folder'), f'{kind}: buttons enabled again')
    app.open(images / 'archives.gcz')
    app.click_folder('arc')
    app.click_folder('packed.SZS')
    page.wait_for_function("document.querySelectorAll('#crumbs li').length === 3")
    _, data = app.save(page.locator('#list tr', has_text='text.txt').locator('.tool'))
    check(data == text, 'GCZ: file from an archive saved')
    # Damaged in the middle of the last file, the ROM of Majora's Mask
    damaged = bytearray((images / 'test.gcz').read_bytes())
    damaged[-1000] ^= 1
    (work / 'damaged.gcz').write_bytes(damaged)
    app.open(work / 'damaged.gcz')
    check('The GCZ data is damaged' in app.matches()[-1], 'Damaged GCZ: ROM reported', app.matches())
    page.click('#tab-explorer')
    page.locator('#list tr', has_text='zelda2e').locator('.tool').click()
    page.wait_for_selector('#zip-text.bad')
    check(page.text_content('#zip-text').startswith('Could not save zelda2e.n64. The GCZ data is damaged'), 'Damaged GCZ: file not saved, with a message', page.text_content('#zip-text'))
    _, files = app.save_zip(page.locator('#zip-folder'))
    page.wait_for_function("document.querySelector('#zip-text').textContent.includes('left out')")
    check('zelda2e.n64' not in files and len(files) == len(expected) - 1 and '1 incomplete file left out' in page.text_content('#zip-text'),
          'Damaged GCZ: ZIP without the file, with a message', page.text_content('#zip-text'))

    # --- Other files ---
    app.open(images / 'roms.gcm')
    check(app.tab() == 'Explore image', 'Image without a supported ROM: starts with the explorer', app.tab())
    app.open(images / 'standalone.tgc')
    check(app.tab() == 'ROMs (1)', 'Standalone TGC', app.tab())
    rom_file = work / 'rom.z64'
    rom_file.write_bytes(rom)
    app.open(rom_file)
    check(app.matches() == ['Supported by SoH 1.2.3, Test ROM'] and not page.is_visible('#tabs'), 'Single ROM checked', app.matches())
    swapped = work / 'swapped.v64'
    swapped.write_bytes(b''.join(rom[i:i + 2][::-1] for i in range(0, len(rom), 2)))
    app.open(swapped)
    check('Convert this ROM first' in app.matches()[0], 'Byte-swapped ROM: hint to convert it', app.matches())
    # Valid ROMs can start with other bytes. Then the extension decides, but not for an image.
    unknown = work / 'unknown.n64'
    unknown.write_bytes(bytes(4) + rom[4:])
    app.open(unknown)
    check(app.matches() == ['Not in any list of supported ROMs'] and 'unknown byte order' in page.text_content('.rom .meta') and
          'NZL' not in page.text_content('.rom .meta'), 'ROM with unknown first bytes: checked, without reading its header', page.text_content('#roms'))
    named = work / 'image.n64'
    named.write_bytes((images / 'standalone.tgc').read_bytes())
    app.open(named)
    check(page.text_content('#kind') == 'TGC image', 'Image named like a ROM: opened as image', page.text_content('#kind'))
    # Cut off in the middle of the last file, the ROM of Majora's Mask
    truncated = work / 'truncated.gcm'
    truncated.write_bytes(image[:start + 100])
    app.open(truncated)
    row = page.locator('.rom', has_text='TLoZ-MM')
    check('missing from the image' in row.text_content() and row.locator('button').count() == 0, 'Truncated image: incomplete ROM can\'t be saved')
    page.click('#tab-explorer')
    _, files = app.save_zip(page.locator('#zip-folder'))
    check('zelda2e.z64' not in files and 'opening.bnr' in files and '1 incomplete file left out' in page.text_content('#zip-text'),
          'Truncated image: ZIP without the incomplete file, with a message', page.text_content('#zip-text'))
    for file, data, expected in (
            ('text.iso', b'no image' * 100, 'This file is not supported.'),
            ('empty.iso', b'', 'This file is not supported.'),
            ('damaged.szs', (images / 'packed.szs').read_bytes()[:300], 'The Yaz0 data is '),
            ('image.wia', b'WIA\x01' + bytes(100), 'WIA images are not supported'),
            ('damaged.rvz', b'RVZ\x01' + bytes(100), 'The RVZ header is damaged'),
            ('short.gcz', (images / 'test.gcz').read_bytes()[:100], 'The image is incomplete: it ends within the GCZ header.'),
            ('short.gcm', image[:500], 'The image is incomplete: it ends within the disc header.')):
        (work / file).write_bytes(data)
        error = app.open(work / file)
        check(expected in error, f'Error message for {file}', error)

    # --- Lists of supported ROMs ---
    github.requests.clear()
    app.start()
    app.open(rom_file)
    check(app.matches() == ['Supported by SoH 1.2.3, Test ROM'] and not github.requests, 'Lists kept for the next visit', github.requests)
    page.evaluate("""() => {
        const lists = JSON.parse(localStorage['gcie-hashes']);
        lists.lastUpdate = new Date(Date.now() - 2 * 3600000).toISOString();
        localStorage['gcie-hashes'] = JSON.stringify(lists);
    }""")
    github.online = False
    app.start()
    app.open(rom_file)
    check(app.matches() == ['Supported by SoH 1.2.3, Test ROM'] and github.requests, 'Outdated lists used if GitHub can\'t be reached', app.matches())
    page.evaluate('localStorage.clear()')
    app.start()
    app.open(rom_file)
    check('Not checked' in app.matches()[0], 'No lists at all', app.matches())

    # --- Not enough memory: simulated for everything that is bigger than the ROMs, and any ZIP counts as a big one ---
    def change(file, old, new):
        source = (root / 'src/GCIE.Web/wwwroot' / file).read_text(encoding='utf-8')
        assert source.count(old) == 1, (file, old)
        page.route(f'**/{file}', lambda route: route.fulfill(body=source.replace(old, new), content_type='text/javascript'))
    change('worker.js', 'const parts = [];', "if (size > 5000) throw new RangeError('Array buffer allocation failed');\n        const parts = [];")
    change('explorer.js', 'const bigZip = 500e6;', 'const bigZip = 1;')
    app.start()
    page.evaluate("""() => {
        window.texts = [];
        new MutationObserver(() => texts.push(document.querySelector('#zip-text').textContent)).observe(document.querySelector('#zip-text'), { childList: true });
    }""")
    app.open(images / 'test.gcz')
    page.click('#tab-explorer')
    page.click('#zip-folder')
    page.wait_for_selector('#zip-text.bad')
    check(page.text_content('#zip-text') == 'Could not create test.zip. The browser may not have enough memory, try smaller folders. (Array buffer allocation failed)'
          and page.is_enabled('#zip-folder'), 'Not enough memory: no ZIP without some of the files, but a message', page.text_content('#zip-text'))
    check('KiB of memory' in page.evaluate('texts.join()'), 'Not enough memory: hint while a big ZIP is created', page.evaluate('texts'))
    page.unroute_all()
    # A ROM that can't be decompressed at first
    change('worker.js', 'const parts = [];', "if (!self.failed) { self.failed = true; throw new RangeError('Array buffer allocation failed'); }\n        const parts = [];")
    app.start()
    app.open(images / 'test.gcz')
    before = app.matches()
    _, data = app.save(page.locator('.rom').nth(0).locator('button'))
    after = app.matches()
    check(before[0] == 'Array buffer allocation failed' and len(data) > 0 and not after[0].startswith('Array') and page.locator('.match.bad').count() == 0,
          'ROM: saving tries again after an error', (before, after))
    page.unroute_all()
    app.start()

    # --- Size of the window: the explorer fills it, everything is visible without scrolling (unless it is very low) ---
    app.open(images / 'test.gcm')
    page.click('#tab-explorer')
    for size in ({'width': 2560, 'height': 1300}, {'width': 1920, 'height': 940}):
        page.set_viewport_size(size)
        bottom = page.evaluate("document.querySelector('footer').getBoundingClientRect().bottom + scrollY")
        check(size['height'] - 40 < bottom <= size['height'], f"Window with {size['width']} x {size['height']}: nothing to scroll", bottom)

    # --- Narrow screen ---
    page.set_viewport_size({'width': 380, 'height': 800})
    app.open(images / 'test.gcm')
    page.click('#tab-explorer')
    check(not page.is_visible('#tree') and page.evaluate('document.documentElement.scrollWidth <= innerWidth'), 'Narrow screen: one column, nothing cut off')

    # --- Without HTTPS (and not on localhost) there is no crypto.subtle ---
    github.requests.clear()
    page.add_init_script("Object.defineProperty(Crypto.prototype, 'subtle', { get: () => undefined })")
    app.start()
    app.open(rom_file)
    check('only allows this on HTTPS pages' in app.matches()[0] and not github.requests, 'No SHA1 without HTTPS: message', app.matches())

    # --- Touch targets ---
    app.open(images / 'archives.gcm')
    # Measures the area that really reacts, which can be bigger than the element: from its middle up, down, left and right
    small = '''() => [...document.querySelectorAll('main button, #search')].filter(e => e.checkVisibility()).map(e => {
        e.scrollIntoView({ block: 'center' });
        const r = e.getBoundingClientRect(), x = r.x + Math.min(r.width / 2, 30), y = r.y + r.height / 2;
        const reach = (dx, dy) => { let n = 0; while (n < 60 && e.contains(document.elementFromPoint(x + dx * n, y + dy * n))) n++; return n; };
        // Both directions start in the middle, so it is counted twice. The browsers round differently, so one pixel may be missing.
        const size = (dx, dy) => reach(-dx, -dy) + reach(dx, dy) - 1;
        // The path in the search results is only a shortcut and may be a bit lower, so the row doesn't fall apart
        return [e.textContent || e.title || e.id, size(1, 0), size(0, 1), e.matches('.path') ? 38 : 43];
    }).filter(([, width, height, minimum]) => width < 43 || height < minimum).map(([name, width, height]) => `${name}: ${width} x ${height}`)'''
    app.click_folder('arc')
    found = page.evaluate(small)
    page.fill('#search', 'arc')
    found += page.evaluate(small)
    check(not found, 'Narrow screen: everything is big enough to tap', found)
    gaps = page.evaluate('''() => [...document.querySelectorAll('#list .text')].map(t => t.children[1].getBoundingClientRect().top - t.children[0].getBoundingClientRect().bottom)''')
    check(len(gaps) > 3 and max(gaps) - min(gaps) < 0.1, 'Narrow screen: same distance between name and path in every row', gaps)

    check(not app.errors, 'No errors in the scripts of the page', app.errors)
    context.close()


def test_start_failure(browser, url):
    """A message instead of a loading bar that never ends. The file itself doesn't matter, any missing one can cause it."""
    for pattern, reason in (('**/worker.js', ''), ('**/dotnet.native.*.wasm', '404'), ('**/System.Private.CoreLib.*.wasm', '404')):
        context = browser.new_context()
        context.route(pattern, lambda route: route.fulfill(status=404, body='Not found'))
        page = context.new_page()
        page.goto(url)
        try:
            page.wait_for_selector('#status.error', timeout=TIMEOUT)
        except TimeoutError:
            pass
        text = page.text_content('#status')
        check(text.startswith('Could not start GCIE. Reload the page') and reason in text and not page.is_visible('#loading'),
              f'Start: message if {pattern[3:]} is missing', text)
        context.close()


def test_slow_start(browser, url, wwwroot):
    """One of the big files of .NET is held back: the progress has to be visible, and a file can already be chosen meanwhile."""
    size = sum(f.stat().st_size for f in (wwwroot / '_framework').glob('*.wasm'))
    expected = int(re.search(r'totalSize = (\d+)', (wwwroot / 'worker.js').read_text(encoding='utf-8')).group(1))
    check(abs(size / expected - 1) < 0.1, 'Loading: total size in worker.js is about right', f'{expected}, but the files have {size} bytes')
    context = browser.new_context()
    page = context.new_page()
    held = []
    context.route('**/_framework/dotnet.native*.wasm', lambda route: held.append(route))
    page.goto(url)
    page.wait_for_selector('#loading', timeout=TIMEOUT)
    page.wait_for_function("document.querySelector('#loading-bar').value > 0.2", timeout=TIMEOUT)
    part = page.evaluate("document.querySelector('#loading-bar').value")
    check(part < 0.6 and 'Loading GCIE' in page.text_content('#loading-text'), 'Loading: progress shown on a slow connection', part)
    while held:
        held.pop().continue_()
    page.wait_for_selector('html[data-ready]', timeout=TIMEOUT)
    check(not page.is_visible('#loading'), 'Loading: progress hidden after a slow start')
    context.close()


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    wwwroot = pathlib.Path(sys.argv[1]).resolve()
    browsers = sys.argv[2:] or ['chromium', 'firefox']
    # A free port, so the test can't use another server by mistake, which may serve an older build
    with socket.socket() as s:
        s.bind(('localhost', 0))
        port = s.getsockname()[1]
    url = f'http://localhost:{port}/'
    # A session of its own: pwsh can be a wrapper that starts another process, and both have to be stopped at the end
    server = subprocess.Popen(['pwsh', '-NoProfile', '-File', root / 'src/GCIE.Web/Start-WebApp.ps1',
                               '-Path', wwwroot, '-Port', str(port), '-NoBrowser'], start_new_session=True)
    try:
        for _ in range(60):
            try:
                urllib.request.urlopen(url, timeout=5).close()
                break
            except OSError:
                if server.poll() is not None:
                    sys.exit('The web server ended unexpectedly.')
                time.sleep(0.5)
        else:
            sys.exit('The web server did not start.')
        with tempfile.TemporaryDirectory() as temp, sync_playwright() as playwright:
            images = pathlib.Path(temp, 'images')
            subprocess.run([sys.executable, '-I', root / 'tests/mkimg.py', images], check=True, stdout=subprocess.DEVNULL)
            for name in browsers:
                browser = getattr(playwright, name).launch()
                print(f'--- {name} {browser.version} ---', flush=True)
                work = pathlib.Path(temp, name)
                work.mkdir()
                test(browser, url, images, work)
                test_start_failure(browser, url)
                test_slow_start(browser, url, wwwroot)
                browser.close()
    finally:
        if os.name == 'nt':
            server.terminate()
        else:
            os.killpg(server.pid, signal.SIGTERM)
        server.wait()
    if failed:
        sys.exit(f'{failed} checks failed.')
    print('All checks passed.')


if __name__ == '__main__':
    main()
