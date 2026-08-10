import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    // Pin to a registered Entra redirect URI port so MSAL sign-in works locally.
    port: 4173,
    strictPort: true,
  },
})
