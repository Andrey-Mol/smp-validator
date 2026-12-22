import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// АРМ разметки открывается сервисом по адресу /markup/.
// Сборка кладётся прямо в wwwroot сервиса; при разработке запросы /api проксируются на сервис.
export default defineConfig({
  base: "/markup/",
  plugins: [react(), {
    name: "server-mode",
    transformIndexHtml() {
      return [{ tag: "script", attrs: { src: "/mode.js" }, injectTo: "head-prepend" }];
    },
  }],
  build: {
    outDir: process.env.MARKUP_OUT || "../../service/src/SmpValidator.Web/wwwroot/markup",
    emptyOutDir: true
  },
  server: {
    proxy: {
      "/mode.js": { target: process.env.VITE_PROXY_TARGET || "http://localhost:5080", changeOrigin: true },
      "/api": { target: process.env.VITE_PROXY_TARGET || "http://localhost:5080", changeOrigin: true }
    }
  }
});
