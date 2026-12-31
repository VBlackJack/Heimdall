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

// An image pasted, dropped or uploaded is stored inside the note as a data: URL. A blob:
// address dies with the page, so the note would lose the image as soon as it is closed.

export const MAX_INLINE_IMAGE_BYTES = 2 * 1024 * 1024;

export const INLINE_IMAGE_TYPES = Object.freeze(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);

export const IMAGE_REJECTED_MESSAGE_TYPE = 'image-rejected';

/** Why a file cannot be stored in the note: 'type', 'size', or null when it can. */
export function imageRefusal(file) {
  if (!INLINE_IMAGE_TYPES.includes(file.type)) {
    return 'type';
  }

  return file.size > MAX_INLINE_IMAGE_BYTES ? 'size' : null;
}

/**
 * The upload handler of the image blocks and inline images. A refused file gives an empty
 * address, which the image input ignores, and `onRefused` is told why.
 */
export function createImageUploader({ readAsDataUrl, onRefused }) {
  return async (file) => {
    const reason = imageRefusal(file);
    if (reason) {
      onRefused(reason);
      return '';
    }

    return readAsDataUrl(file);
  };
}

/**
 * The pasted or dropped images that can be stored, as a FileList-like value. The editor
 * makes one image node per image it is given, so a refused one is taken out beforehand
 * rather than inserted without an address. A file that is no image is left out silently,
 * as the editor does.
 */
export function acceptedImages(files, onRefused) {
  const accepted = [];

  for (let index = 0; index < files.length; index++) {
    const file = files.item(index);
    if (!file?.type.startsWith('image/')) {
      continue;
    }

    const reason = imageRefusal(file);
    if (reason) {
      onRefused(reason);
    } else {
      accepted.push(file);
    }
  }

  return { length: accepted.length, item: (index) => accepted[index] ?? null };
}
