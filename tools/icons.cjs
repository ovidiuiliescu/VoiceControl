// Only needed after editing the SVG. From the repository root, run
// npm install --prefix bin/artwork --no-save @resvg/resvg-js@2.6.2
// node tools/icons.cjs
const fs = require('node:fs');
const { Resvg } = require('../bin/artwork/node_modules/@resvg/resvg-js');

const svg = fs.readFileSync('Assets/VoiceControl.svg');
// Center the narrow bars on physical pixels at small Windows shell sizes.
const hints = new Map([
    [16, [8, 'M20 48V64 M36 40V72 M52 32L64 80L76 32 M92 40V72 M108 48V64']],
    [20, [9, 'M22.4 48V64 M35.2 39V73 M48 32L64 80L80 32 M92.8 39V73 M105.6 48V64']],
    [24, [10, 'M21.33 48V64 M37.33 40V72 M50 32L64 80L78 32 M90.67 40V72 M106.67 48V64']],
    [32, [8.5, 'M20 48V64 M36 40V72 M50 32L64 80L78 32 M92 40V72 M108 48V64']]
]);
function render(size) {
    let source = svg;
    if (hints.has(size)) {
        const [width, wave] = hints.get(size);
        source = svg.toString().replace(/<path d="[^"]+"/, '<path d="' + wave + '"')
            .replace(/stroke-width="[^"]+"/, 'stroke-width="' + width + '"');
    }
    return new Resvg(source, { fitTo: { mode: 'width', value: size } }).render().asPng();
}
const sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
const directory = Buffer.alloc(6 + 16 * sizes.length);
directory.writeUInt16LE(1, 2); // ICO
directory.writeUInt16LE(sizes.length, 4);
let offset = directory.length;
const frames = sizes.map((size, index) => {
    const png = render(size);
    const entry = 6 + 16 * index;
    directory[entry] = directory[entry + 1] = size % 256; // 0 encodes 256
    directory.writeUInt16LE(1, entry + 4);
    directory.writeUInt16LE(32, entry + 6);
    directory.writeUInt32LE(png.length, entry + 8);
    directory.writeUInt32LE(offset, entry + 12);
    offset += png.length;
    return png;
});
fs.writeFileSync('Assets/VoiceControl.png', render(1024));
fs.writeFileSync('Assets/VoiceControl.ico', Buffer.concat([directory, ...frames]));
