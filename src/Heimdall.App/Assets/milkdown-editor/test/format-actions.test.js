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

import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { createFormatActions, listItemsToTasks } from '../src/format-actions.js';

// Each command stands for itself: the tests read which one an entry runs, and with what.
const commands = new Proxy({}, { get: (_target, name) => name });

function recorded() {
  const calls = [];
  const actions = createFormatActions({
    commands,
    call: (command, payload) => calls.push(payload === undefined ? [command] : [command, payload]),
  });

  return { calls, actions };
}

const expected = {
  bold: [['toggleStrong']],
  italic: [['toggleEmphasis']],
  strikethrough: [['toggleStrikethrough']],
  inlineCode: [['toggleInlineCode']],
  codeBlock: [['createCodeBlock']],
  blockquote: [['wrapInBlockquote']],
  image: [['insertImage', { src: '' }]],
  heading1: [['wrapInHeading', 1]],
  heading2: [['wrapInHeading', 2]],
  heading3: [['wrapInHeading', 3]],
  bulletList: [['wrapInBulletList']],
  numberedList: [['wrapInOrderedList']],
  table: [['insertTable', { row: 2, col: 3 }]],
  horizontalRule: [['insertHr']],
};

describe('createFormatActions', () => {
  for (const [name, calls] of Object.entries(expected)) {
    it(`runs an editor command for ${name}`, () => {
      const { actions, calls: seen } = recorded();

      actions[name]();

      assert.deepEqual(seen, calls);
    });
  }
});

// A bullet list of two items: item at 1, its paragraph "one" at 2..7, second item at 8.
function listState(from, to) {
  const paragraph = { nodeSize: 5 };
  const item = (checked) => ({ type: { name: 'list_item' }, attrs: { checked }, firstChild: paragraph });
  const marked = [];

  return {
    marked,
    state: {
      selection: { from, to },
      doc: {
        nodesBetween: (_from, _to, visit) => {
          visit(item(null), 1);
          visit(item(null), 8);
        },
      },
      tr: { setNodeMarkup: (pos, _type, attrs) => marked.push([pos, attrs.checked]) },
    },
  };
}

describe('listItemsToTasks', () => {
  it('turns only the items the selection touches into unchecked tasks', () => {
    const { state, marked } = listState(3, 6);

    listItemsToTasks(state);

    assert.deepEqual(marked, [[1, false]]);
  });
});
