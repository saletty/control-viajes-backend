import process from 'node:process'
import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig(({ mode, command }) => {
  const env = loadEnv(mode, process.cwd(), '')
  const apiUrl = process.env.VITE_API_URL || env.VITE_API_URL

  if (command === 'build' && !apiUrl) {
    throw new Error('VITE_API_URL must be set to the backend origin before building the frontend.')
  }

  return {
    plugins: [react()],
  }
})
