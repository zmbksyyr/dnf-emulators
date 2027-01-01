import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// GMService 将构建产物挂载到 /console/。开发代理只转发本机工作台的同源请求。
export default defineConfig({
  base: "./",
  plugins: [react()],
  server: {
    host: "127.0.0.1",
    port: 8778,
    strictPort: true,
    proxy: {
      "/api": {
        target: "http://127.0.0.1:18082",
        changeOrigin: true,
        configure(proxy) {
          proxy.on("proxyReq", (outgoing, incoming) => {
            if (incoming.headers.origin === "http://127.0.0.1:8778") {
              outgoing.setHeader("Origin", "http://127.0.0.1:18082");
            }
          });
        },
      },
    },
  },
});
