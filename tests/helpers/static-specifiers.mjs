// Parse (but never link or execute) the batch with Node's own ECMAScript parser.
// This worker alone needs --experimental-vm-modules; normal test commands stay unchanged.
import { readFileSync } from 'node:fs';
import { SourceTextModule } from 'node:vm';

const sources = JSON.parse(readFileSync(0, 'utf8'));
const specs = sources.map(([file, source]) => {
  const module = new SourceTextModule(source, { identifier: file });
  // moduleRequests is available on current Node; older supported versions expose dependencySpecifiers.
  return [file, module.moduleRequests?.map(request => request.specifier) ?? module.dependencySpecifiers];
});
process.stdout.write(JSON.stringify(specs));
