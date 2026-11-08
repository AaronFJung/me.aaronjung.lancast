// vite-plugin-singlefile always writes index.html. Unity loads it with Resources.Load<TextAsset>("LanCastClient"),
// so rename it. We overwrite in place so the committed LanCastClient.html.meta (and its GUID) stays valid.
import { renameSync, existsSync, rmSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { dirname, join } from 'node:path'

const outDir = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'Runtime', 'Resources')
const from = join(outDir, 'index.html')
const to = join(outDir, 'LanCastClient.html')

if (!existsSync(from)) {
  console.error(`Expected ${from} after vite build, but it is missing.`)
  process.exit(1)
}
if (existsSync(to)) rmSync(to)
renameSync(from, to)
console.log(`Wrote ${to}`)
