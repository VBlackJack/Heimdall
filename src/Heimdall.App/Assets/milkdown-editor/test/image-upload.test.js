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

import {
  MAX_INLINE_IMAGE_BYTES,
  acceptedImages,
  createImageUploader,
} from '../src/image-upload.js';

const image = (type, size = 16) => ({ type, size });

function uploader() {
  const refused = [];
  return {
    refused,
    upload: createImageUploader({
      readAsDataUrl: async (file) => `data:${file.type};base64,AAAA`,
      onRefused: (reason) => refused.push(reason),
    }),
  };
}

const fileList = (...files) => ({ length: files.length, item: (i) => files[i] });

describe('createImageUploader', () => {
  for (const type of ['image/png', 'image/jpeg', 'image/gif', 'image/webp']) {
    it(`stores a ${type} inside the note`, async () => {
      const { upload, refused } = uploader();

      assert.equal(await upload(image(type)), `data:${type};base64,AAAA`);
      assert.deepEqual(refused, []);
    });
  }

  it('takes an image of exactly the limit', async () => {
    const { upload, refused } = uploader();

    assert.notEqual(await upload(image('image/png', MAX_INLINE_IMAGE_BYTES)), '');
    assert.deepEqual(refused, []);
  });

  it('refuses a larger image and says why', async () => {
    const { upload, refused } = uploader();

    assert.equal(await upload(image('image/png', MAX_INLINE_IMAGE_BYTES + 1)), '');
    assert.deepEqual(refused, ['size']);
  });

  it('refuses another image type and says why', async () => {
    const { upload, refused } = uploader();

    assert.equal(await upload(image('image/svg+xml')), '');
    assert.deepEqual(refused, ['type']);
  });
});

describe('acceptedImages', () => {
  it('keeps the images that can be stored and reports the others', () => {
    const refused = [];
    const png = image('image/png');

    const kept = acceptedImages(
      fileList(image('image/bmp'), png, image('image/png', MAX_INLINE_IMAGE_BYTES + 1)),
      (reason) => refused.push(reason),
    );

    assert.equal(kept.length, 1);
    assert.equal(kept.item(0), png);
    assert.deepEqual(refused, ['type', 'size']);
  });

  it('drops a file that is no image without a word', () => {
    const refused = [];

    const kept = acceptedImages(fileList(image('text/plain')), (reason) => refused.push(reason));

    assert.equal(kept.length, 0);
    assert.deepEqual(refused, []);
  });
});
