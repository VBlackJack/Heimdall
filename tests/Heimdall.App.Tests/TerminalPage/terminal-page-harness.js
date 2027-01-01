/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

// Runs the script of the shipped terminal page in node, on the shipped xterm.js.
// Only the DOM and the fit and WebGL addons are stand-ins: parser, buffer, markers and the
// write queue are xterm's own. Decorations and viewport scrolls need a renderer, so they are
// recorded instead. Usage: node terminal-page-harness.js <page.html> < steps.json
'use strict';

const fs = require('fs');
const vm = require('vm');

// An element that accepts anything the page does with its chrome.
function stub() {
    const values = {};
    return new Proxy(() => {}, {
        get(target, name) {
            if (name in values) { return values[name]; }
            if (name === Symbol.toPrimitive) { return () => 0; }
            if (name === 'then') { return undefined; }
            values[name] = stub();
            return values[name];
        },
        set(target, name, value) { values[name] = value; return true; },
        apply() { return stub(); },
        construct() { return stub(); }
    });
}

const posted = [];
const errors = [];
const writes = [];
let hostListener = null;
let term = null;
let keyHandler = null;
const markers = [];
const decorations = [];
// The row height of the stand-in screen a decoration is rendered in.
const cellHeightPixels = 9;
const scrolls = [];
// The #terminal element, and the sizes the fit and the screen report once a pane is given.
const paneElement = stub();
const cellWidthPixels = 8;
const leftPaddingPixels = 4;
let paneCapacity;
// The page reads Date.now; the first clock step freezes it, later ones move it.
const realNow = Date.now;
let frozenAt = null;

globalThis.self = globalThis;
globalThis.window = globalThis;
globalThis.innerWidth = 800;
globalThis.innerHeight = 600;
globalThis.devicePixelRatio = 1;
globalThis.addEventListener = () => {};
globalThis.matchMedia = () => ({ matches: false });
globalThis.ResizeObserver = class { observe() {} };
globalThis.document = stub();
const anyElement = document.getElementById;
document.getElementById = (id) => (id === 'terminal' ? paneElement : anyElement(id));
globalThis.getComputedStyle = () => ({ paddingLeft: leftPaddingPixels + 'px', paddingRight: leftPaddingPixels + 'px' });
// No web fonts here: the stand-in would answer with a promise that never settles.
document.fonts = undefined;
globalThis.chrome = {
    webview: {
        postMessage: (message) => posted.push(message),
        addEventListener: (name, listener) => { hostListener = listener; }
    }
};

const html = fs.readFileSync(process.argv[2], 'utf8');
const scripts = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map((match) => match[1]);

// The first inline script is xterm.js itself, the last one is the page.
vm.runInThisContext(scripts[0]);
const XtermTerminal = globalThis.Terminal;
globalThis.Terminal = class extends XtermTerminal {
    constructor(options) {
        super(options);
        term = this;
    }
    open() {}
    loadAddon() {}
    focus() {}
    attachCustomKeyEventHandler(handler) { keyHandler = handler; }
    scrollToLine(line) { scrolls.push(line); }
    scrollToBottom() { scrolls.push(-1); }
    registerMarker(offset) {
        const marker = super.registerMarker(offset);
        if (marker) { markers.push(marker); }
        return marker;
    }
    registerDecoration(options) {
        const record = { line: options.marker.line, style: {}, disposed: false };
        decorations.push(record);
        return {
            // xterm puts a decoration in a container inside the screen element.
            onRender: (render) => render({
                style: record.style,
                parentElement: { parentElement: { offsetHeight: this.rows * cellHeightPixels } }
            }),
            dispose: () => { record.disposed = true; }
        };
    }
    write(data, callback) {
        writes.push(typeof data === 'string' ? data : Buffer.from(data).toString('utf8'));
        super.write(data, callback);
    }
};
globalThis.FitAddon = { FitAddon: class { fit() {} proposeDimensions() { return paneCapacity; } } };
globalThis.WebglAddon = { WebglAddon: class { constructor() { throw new Error('no WebGL'); } } };
vm.runInThisContext(scripts[scripts.length - 1]);

function send(message) {
    try {
        hostListener({ data: message });
    } catch (error) {
        errors.push(String(error.message));
    }
}

// Gives the page a pane too small for any held grid, with a screen that can be measured.
function showPane(pane) {
    paneCapacity = { cols: 1, rows: 1 };
    paneElement.scrollLeft = 0;
    paneElement.scrollTop = 0;
    paneElement.clientWidth = pane.clientWidth;
    paneElement.clientHeight = pane.clientHeight;
    const screen = {
        offsetLeft: leftPaddingPixels,
        offsetTop: leftPaddingPixels,
        get offsetWidth() { return term.cols * cellWidthPixels; },
        get offsetHeight() { return term.rows * cellHeightPixels; }
    };
    const viewport = { offsetWidth: 0, clientWidth: 0 };
    Object.defineProperty(term, 'element', {
        configurable: true,
        value: { style: {}, querySelector: (selector) => (selector === '.xterm-screen' ? screen : viewport) }
    });
}

// Waits until xterm has parsed everything, including what the page still held back.
async function drain() {
    let count = -1;
    while (count !== writes.length) {
        count = writes.length;
        await new Promise((resolve) => XtermTerminal.prototype.write.call(term, '', resolve));
        await new Promise((resolve) => setTimeout(resolve, 0));
    }
}

async function run() {
    const steps = JSON.parse(fs.readFileSync(0, 'utf8'));
    for (const step of steps) {
        if (step.host !== undefined) {
            send(step.host);
        } else if (step.data !== undefined) {
            send('data:' + Buffer.from(step.data, 'utf8').toString('base64'));
        } else if (step.flood !== undefined) {
            // Sent without yielding, so the parser cannot keep up: one burst.
            const line = step.flood.line + '\r\n';
            const message = 'data:' + Buffer.from(line.repeat(step.flood.linesPerMessage), 'utf8').toString('base64');
            for (let i = 0; i < step.flood.messages; i++) { send(message); }
        } else if (step.clock !== undefined) {
            if (frozenAt === null) { frozenAt = realNow(); }
            const now = frozenAt + step.clock;
            Date.now = () => now;
        } else if (step.pane !== undefined) {
            showPane(step.pane);
        } else if (step.key !== undefined) {
            keyHandler({
                type: 'keydown', ctrlKey: true, shiftKey: true, altKey: false, metaKey: false,
                key: step.key, code: '', keyCode: 0, preventDefault() {}
            });
        } else if (step.drain) {
            await drain();
        }
    }
    await drain();

    const buffer = term.buffer.normal;
    const lines = [];
    for (let row = 0; row < buffer.length; row++) {
        lines.push(buffer.getLine(row).translateToString(true));
    }

    // A flood is megabytes: only the small writes are worth returning.
    process.stdout.write(JSON.stringify({
        posted: posted,
        errors: errors,
        writes: writes.filter((text) => text.length < 4096),
        lines: lines.filter((text) => text !== '').slice(-200),
        api: {
            terminal: typeof term.registerOscHandler,
            parser: typeof term.parser.registerOscHandler
        },
        liveMarkers: markers.filter((marker) => !marker.isDisposed).length,
        decorations: decorations.slice(-20),
        decorationCount: decorations.length,
        scrolls: scrolls,
        paneScrollLeft: paneCapacity ? paneElement.scrollLeft : null
    }));
    process.exit(0);
}

run();
