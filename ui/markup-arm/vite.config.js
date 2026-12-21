import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// АРМ разметки открывается сервисом по адресу /markup/.
// Сборка кладётся прямо в wwwroot сервиса; при разработке запросы /api проксируются на сервис.
export default defineConfig({
  base: "/markup/",
  plugins: [react()],
  build: {
    outDir: process.env.MARKUP_OUT || "../../service/src/SmpValidator.Web/wwwroot/markup",
    emptyOutDir: true
  },
  server: {
    proxy: {
      "/api": { target: process.env.VITE_PROXY_TARGET || "http://localhost:5080", changeOrigin: true }
    }
  }
});
