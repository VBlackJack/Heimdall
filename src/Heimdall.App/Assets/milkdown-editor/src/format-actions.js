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

// The formatting entries of the context menu. Each one runs an editor command: Markdown
// characters inserted as text are no formatting, and are saved escaped.

const TABLE_SIZE = Object.freeze({ row: 2, col: 3 });

/**
 * The menu actions that are a single editor command (or one command per heading level).
 * `commands` names the editor's commands and `call` runs one of them.
 */
export function createFormatActions({ commands, call }) {
  const run = (command, payload) => () => call(command, payload);

  return {
    bold: run(commands.toggleStrong),
    italic: run(commands.toggleEmphasis),
    strikethrough: run(commands.toggleStrikethrough),
    inlineCode: run(commands.toggleInlineCode),
    codeBlock: run(commands.createCodeBlock),
    blockquote: run(commands.wrapInBlockquote),
    image: run(commands.insertImage, { src: '' }),
    heading1: run(commands.wrapInHeading, 1),
    heading2: run(commands.wrapInHeading, 2),
    heading3: run(commands.wrapInHeading, 3),
    bulletList: run(commands.wrapInBulletList),
    numberedList: run(commands.wrapInOrderedList),
    table: run(commands.insertTable, TABLE_SIZE),
    horizontalRule: run(commands.insertHr),
  };
}

/**
 * A transaction that makes an unchecked task of every list item whose own first line the
 * selection touches. The presets have no command for it. A parent item of a nested list is
 * left alone unless its own line is selected.
 */
export function listItemsToTasks(state) {
  const { from, to } = state.selection;
  const { tr } = state;

  state.doc.nodesBetween(from, to, (node, pos) => {
    if (node.type.name !== 'list_item' || node.attrs.checked != null) {
      return;
    }

    // One position opens the item, the next one its first line.
    const lineStart = pos + 2;
    const lineEnd = pos + node.firstChild.nodeSize;
    if (from <= lineEnd && to >= lineStart) {
      tr.setNodeMarkup(pos, undefined, { ...node.attrs, checked: false });
    }
  });

  return tr;
}
