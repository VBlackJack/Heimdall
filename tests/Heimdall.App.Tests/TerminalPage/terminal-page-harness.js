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
// write queue are xterm's own. Usage: node terminal-page-harness.js <page.html> < steps.json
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

globalThis.self = globalThis;
globalThis.window = globalThis;
globalThis.innerWidth = 800;
globalThis.innerHeight = 600;
globalThis.devicePixelRatio = 1;
globalThis.addEventListener = () => {};
globalThis.matchMedia = () => ({ matches: false });
globalThis.ResizeObserver = class { observe() {} };
globalThis.document = stub();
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
    write(data, callback) {
        writes.push(typeof data === 'string' ? data : Buffer.from(data).toString('utf8'));
        super.write(data, callback);
    }
};
globalThis.FitAddon = { FitAddon: class { fit() {} proposeDimensions() { return undefined; } } };
globalThis.WebglAddon = { WebglAddon: class { constructor() { throw new Error('no WebGL'); } } };
vm.runInThisContext(scripts[scripts.length - 1]);

function send(message) {
    try {
        hostListener({ data: message });
    } catch (error) {
        errors.push(String(error.message));
    }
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
        lines: lines.filter((text) => text !== '').slice(-200)
    }));
    process.exit(0);
}

run();
