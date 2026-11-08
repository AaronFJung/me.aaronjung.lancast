import react from '@vitejs/plugin-react'
import { defineConfig, loadEnv } from 'vite'
import { viteSingleFile } from 'vite-plugin-singlefile'

export default defineConfig(({ mode }) => {
  // For `npm run dev`: set VITE_HEADSET_IP (e.g. in .env.local) to the headset's address.
  const env = loadEnv(mode, process.cwd(), '')
  const headset = `http://${env.VITE_HEADSET_IP ?? '192.168.8.174'}:8876`

  return {
    plugins: [react(), viteSingleFile()],
    build: {
      outDir: '../Runtime/Resources',
      emptyOutDir: false,
    },
    server: {
      proxy: { '/lancast': headset },
    },
  }
})
