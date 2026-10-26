import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { defineConfig, loadEnv } from 'vite'

export default defineConfig(({ mode }) => {
  const publicSettings = loadEnv(mode, process.cwd(), 'VITE_')
  if (Object.keys(publicSettings).some((key) => key !== 'VITE_API_BASE_URL')) {
    throw new Error('Only VITE_API_BASE_URL may be exposed to the browser. Keep secrets in backend secret files.')
  }
  const apiUrl = new URL(publicSettings.VITE_API_BASE_URL || '/backend', 'http://localhost')
  if (apiUrl.username || apiUrl.password || apiUrl.search || apiUrl.hash) {
    throw new Error('VITE_API_BASE_URL must not contain credentials, query parameters, or a fragment.')
  }
  return {
    plugins: [react(), tailwindcss()],
    server: {
      proxy: {
        '/backend': {
          target: 'http://localhost:5080',
          changeOrigin: true,
          rewrite: (path) => path.replace(/^\/backend/, ''),
        },
      },
    },
  }
})
