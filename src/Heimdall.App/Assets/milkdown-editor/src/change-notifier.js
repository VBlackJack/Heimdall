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

export const CHANGE_MESSAGE_TYPE = 'change';

/**
 * Debounced posting of the editor's markdown to the host. The message says whether the
 * person edited the note ('dirty'): the host saves only a note that was edited, so a change
 * the editor made by itself (the trailing paragraph it appends on open) is reported but not
 * written to the file.
 *
 * `isUserEdited` is read when the change arrives, not when the timer fires, so a note
 * switch inside the debounce window does not turn an edit into a clean change.
 *
 * Every message carries the revision of the content the host last loaded (once the host has
 * given one), taken when the change arrives: a message the host receives after it loaded
 * another note names the old revision, and the host drops it instead of saving it into the
 * new note. `reset` (a new note loaded) cancels a pending message for the same reason.
 *
 * `flush` answers the host's question "what does the editor hold now": it cancels the pending
 * message and posts the live document at once, with the host's request id, so the host can
 * save it before it switches notes. `serialize` reads the live document; a markdown passed to
 * `notify` is used instead when given.
 */
export function createChangeNotifier({ post, isUserEdited, serialize, delayMs, setTimer, clearTimer }) {
  let timer = 0;
  let pending = false;
  let pendingDirty = false;
  let revision;

  function buildPayload(markdown, dirty, messageRevision, requestId) {
    const payload = { markdown, dirty };
    if (messageRevision !== undefined) {
      payload.revision = messageRevision;
    }

    if (requestId !== undefined) {
      payload.requestId = requestId;
    }

    return payload;
  }

  function cancel() {
    if (pending) {
      clearTimer(timer);
    }

    timer = 0;
    pending = false;
    pendingDirty = false;
  }

  return {
    notify(markdown) {
      const dirty = Boolean(isUserEdited());
      const messageRevision = revision;
      cancel();
      pending = true;
      pendingDirty = dirty;
      timer = setTimer(() => {
        pending = false;
        pendingDirty = false;
        post({
          type: CHANGE_MESSAGE_TYPE,
          payload: buildPayload(markdown ?? serialize(), dirty, messageRevision),
        });
      }, delayMs);
    },

    reset(newRevision) {
      cancel();
      revision = newRevision;
    },

    flush(requestId) {
      const dirty = pendingDirty || Boolean(isUserEdited());
      cancel();
      post({
        type: CHANGE_MESSAGE_TYPE,
        payload: buildPayload(serialize(), dirty, revision, requestId),
      });
    },

    hasPending() {
      return pending;
    },
  };
}
