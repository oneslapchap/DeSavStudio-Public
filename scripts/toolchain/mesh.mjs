// The only input is a validated, bounded triangle list. Positions stay in Studio.
import { readFileSync } from 'node:fs';

const metadata = JSON.parse(readFileSync(new URL('./node_modules/meshoptimizer/package.json', import.meta.url), 'utf8'));
if (metadata.name !== 'meshoptimizer' || metadata.version !== '1.2.0') throw new Error('Unexpected meshoptimizer package.');
const { MeshoptEncoder } = await import('./node_modules/meshoptimizer/meshopt_encoder.js');
if (!MeshoptEncoder.supported) throw new Error('WebAssembly is unavailable.');
await MeshoptEncoder.ready;

const input = JSON.parse(process.argv[2]);
if (!Array.isArray(input) || !input.length || input.length > 512 * 3 || input.length % 3 ||
    input.some(index => !Number.isInteger(index) || index < 0 || index >= 384)) {
    throw new Error('Expected avatar triangle indices.');
}
const indices = Uint32Array.from(input);
const [remap, used] = MeshoptEncoder.reorderMesh(indices, true, false);
if (used !== remap.length) throw new Error('Unused vertices.');
process.stdout.write(JSON.stringify([[...indices], [...remap]]));
