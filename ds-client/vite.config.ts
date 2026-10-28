import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { defineConfig, loadEnv } from 'vite'

export default defineConfig(async ({ mode }) => {
  const publicSettings = loadEnv(mode, process.cwd(), 'VITE_')
  if (Object.keys(publicSettings).some((key) => key !== 'VITE_API_BASE_URL')) {
    throw new Error('Only VITE_API_BASE_URL may be exposed to the browser. Keep secrets in backend secret files.')
  }
  const apiUrl = new URL(publicSettings.VITE_API_BASE_URL || '/backend', 'http://localhost')
  const apiBase = publicSettings.VITE_API_BASE_URL || '/backend'
  if (!/^\/(?!\/)[A-Za-z0-9/_-]+$/.test(apiBase) || apiUrl.username || apiUrl.password || apiUrl.search || apiUrl.hash) {
    throw new Error('VITE_API_BASE_URL must be a same-origin backend path, without credentials, query parameters, or a fragment.')
  }
  return {
    plugins: [react(), tailwindcss(), ...(mode === 'fixtures' ? [(await import('./fixtures/backend.js')).fixtureBackend()] : [])],
    server: {
      proxy: {
        '/backend': {
          target: 'http://localhost:5080',
          changeOrigin: true,
          rewrite: (path: string) => path.replace(/^\/backend/, ''),
        },
      },
    },
  }
})
