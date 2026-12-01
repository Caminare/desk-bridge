import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { H264StreamDecoder, canDecodeH264, type DecodedPicture, type VideoDecoderFactory, type VideoDecoderLike } from '../src/lib/h264Decoder.js';

class FakePicture implements DecodedPicture {
  closed = false;
  constructor(readonly displayWidth: number, readonly displayHeight: number, readonly timestamp: number) {}
  close() {
    this.closed = true;
  }
}

class FakeDecoder implements VideoDecoderLike {
  state = 'unconfigured';
  config?: VideoDecoderConfig;
  chunks: Array<{ type: string; timestamp: number; data: Uint8Array }> = [];
  /** Emit a picture for each chunk right away (a decoder that holds frames back sets this false). */
  autoOutput = true;
  constructor(readonly init: { output: (frame: DecodedPicture) => void; error: (e: Error) => void }) {}
  configure(config: VideoDecoderConfig) {
    if (config.codec === 'avc1.BAD000') throw new Error('unsupported');
    this.config = config;
    this.state = 'configured';
  }
  decode(chunk: EncodedVideoChunk) {
    const c = chunk as unknown as { type: string; timestamp: number; data: Uint8Array };
    this.chunks.push(c);
    if (this.autoOutput) queueMicrotask(() => this.init.output(new FakePicture(this.config!.codedWidth!, this.config!.codedHeight!, c.timestamp)));
  }
  close() {
    this.state = 'closed';
  }
}

function fakeFactory() {
  const decoders: FakeDecoder[] = [];
  const factory: VideoDecoderFactory = {
    createDecoder: (init) => {
      const d = new FakeDecoder(init);
      decoders.push(d);
      return d;
    },
    createChunk: (init) => init as unknown as EncodedVideoChunk,
  };
  return { factory, decoders };
}

const au = (n: number) => new Uint8Array([0, 0, 0, 1, n]);

describe('H264StreamDecoder', () => {
  test('an IDR configures the decoder; deltas decode in order on the same decoder', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    const first = (await dec.decode(au(1), true, 'avc1.42E01F', 640, 360)) as FakePicture;
    const second = (await dec.decode(au(2), false, 'avc1.42E01F', 640, 360)) as FakePicture;
    assert.equal(decoders.length, 1);
    assert.deepEqual(decoders[0].config, { codec: 'avc1.42E01F', codedWidth: 640, codedHeight: 360, optimizeForLatency: true });
    assert.deepEqual(decoders[0].chunks.map((c) => c.type), ['key', 'delta']);
    assert.ok(second.timestamp > first.timestamp);
    assert.equal(first.displayWidth, 640);
  });

  test('a delta with no IDR before it is refused without creating a decoder', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    await assert.rejects(dec.decode(au(1), false, 'avc1.42E01F', 640, 360), /no reference/);
    assert.equal(decoders.length, 0);
  });

  test('an IDR with the same codec and size keeps the decoder; a new size makes a new one', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    await dec.decode(au(1), true, 'avc1.42E01F', 640, 360);
    await dec.decode(au(2), true, 'avc1.42E01F', 640, 360);
    assert.equal(decoders.length, 1);
    await dec.decode(au(3), true, 'avc1.42E01F', 1280, 720);
    assert.equal(decoders.length, 2);
    assert.equal(decoders[0].state, 'closed');
    assert.equal(decoders[1].config!.codedWidth, 1280);
  });

  test('a decode error rejects the frame and requires an IDR next', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    await dec.decode(au(1), true, 'avc1.42E01F', 640, 360);
    decoders[0].autoOutput = false;
    const pending = dec.decode(au(2), false, 'avc1.42E01F', 640, 360);
    decoders[0].init.error(new Error('corrupt'));
    await assert.rejects(pending, /corrupt/);
    assert.equal(dec.ready, false);
    await assert.rejects(dec.decode(au(3), false, 'avc1.42E01F', 640, 360), /no reference/);
    await dec.decode(au(4), true, 'avc1.42E01F', 640, 360);
    assert.equal(decoders.length, 2);
  });

  test('an unsupported codec rejects the IDR', async () => {
    const { factory } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    await assert.rejects(dec.decode(au(1), true, 'avc1.BAD000', 640, 360), /unsupported/);
    assert.equal(dec.ready, false);
  });

  test('a decoder that holds a frame back times out and is dropped', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory, 30);
    await dec.decode(au(1), true, 'avc1.42E01F', 640, 360);
    decoders[0].autoOutput = false;
    await assert.rejects(dec.decode(au(2), false, 'avc1.42E01F', 640, 360), /timed out/);
    assert.equal(decoders[0].state, 'closed');
  });

  test('a picture that arrives after a reset is closed, not delivered', async () => {
    const { factory, decoders } = fakeFactory();
    const dec = new H264StreamDecoder(factory);
    await dec.decode(au(1), true, 'avc1.42E01F', 640, 360);
    const old = decoders[0];
    dec.reset();
    const late = new FakePicture(640, 360, 0);
    old.init.output(late);
    assert.equal(late.closed, true);
  });
});

test('canDecodeH264 is false without WebCodecs', async () => {
  assert.equal(typeof (globalThis as { VideoDecoder?: unknown }).VideoDecoder, 'undefined');
  assert.equal(await canDecodeH264(), false);
});
