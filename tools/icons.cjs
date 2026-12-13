// Only needed after editing the SVG. From the repository root, run
// npm install --prefix bin/artwork --no-save @resvg/resvg-js@2.6.2
// node tools/icons.cjs
const fs = require('node:fs');
const { Resvg } = require('../bin/artwork/node_modules/@resvg/resvg-js');

const svg = fs.readFileSync('Assets/VoiceControl.svg');
const sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
const directory = Buffer.alloc(6 + 16 * sizes.length);
directory.writeUInt16LE(1, 2); // ICO
directory.writeUInt16LE(sizes.length, 4);
let offset = directory.length;
const frames = sizes.map((size, index) => {
    const png = new Resvg(svg, { fitTo: { mode: 'width', value: size } }).render().asPng();
    const entry = 6 + 16 * index;
    directory[entry] = directory[entry + 1] = size % 256; // 0 encodes 256
    directory.writeUInt16LE(1, entry + 4);
    directory.writeUInt16LE(32, entry + 6);
    directory.writeUInt32LE(png.length, entry + 8);
    directory.writeUInt32LE(offset, entry + 12);
    offset += png.length;
    return png;
});
fs.writeFileSync('Assets/VoiceControl.png', frames.at(-1));
fs.writeFileSync('Assets/VoiceControl.ico', Buffer.concat([directory, ...frames]));
