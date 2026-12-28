package com.dnfcn.server.web;

import com.dnfcn.server.config.DnfProperties;
import com.dnfcn.server.config.ServerConfigService;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.context.annotation.Configuration;
import org.springframework.web.socket.BinaryMessage;
import org.springframework.web.socket.CloseStatus;
import org.springframework.web.socket.WebSocketSession;
import org.springframework.web.socket.config.annotation.EnableWebSocket;
import org.springframework.web.socket.config.annotation.WebSocketConfigurer;
import org.springframework.web.socket.config.annotation.WebSocketHandlerRegistry;
import org.springframework.web.socket.handler.BinaryWebSocketHandler;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URI;
import java.nio.ByteBuffer;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * 网页端（/webplay/）同源 WebSocket <-> 本机 TCP 游戏协议桥接网关。
 * <ul>
 *   <li>/ws/bridge?port=7001：转发至本机网关端口（受 dnf.bridge.ports 白名单限制）。</li>
 *   <li>/ws/channel/{port}：转发至本机频道端口（受当前服务器频道列表白名单限制）。</li>
 *   <li>强制开启 TCP_NODELAY，使用 Java 虚拟线程异步读取 TCP 下行流。</li>
 * </ul>
 */
@Configuration
@EnableWebSocket
public class WebPlayGatewayConfig implements WebSocketConfigurer {

    private final DnfProperties props;
    private final ServerConfigService config;

    public WebPlayGatewayConfig(DnfProperties props, ServerConfigService config) {
        this.props = props;
        this.config = config;
    }

    @Override
    public void registerWebSocketHandlers(WebSocketHandlerRegistry registry) {
        BridgeHandler handler = new BridgeHandler(props, config);
        registry.addHandler(handler, "/ws/bridge", "/ws/channel/*")
                .setAllowedOriginPatterns("*");
    }

    private static final class BridgeHandler extends BinaryWebSocketHandler {

        private static final Logger log = LoggerFactory.getLogger(BridgeHandler.class);
        private static final int CONNECT_TIMEOUT_MS = 4000;
        private static final int READ_BUF_SIZE = 32 * 1024;

        private final DnfProperties props;
        private final ServerConfigService config;
        private final Map<String, Socket> sockets = new ConcurrentHashMap<>();

        BridgeHandler(DnfProperties props, ServerConfigService config) {
            this.props = props;
            this.config = config;
        }

        @Override
        public void afterConnectionEstablished(WebSocketSession session) throws Exception {
            Integer port = resolveTargetPort(session.getUri());
            if (port == null || !isAllowedPort(port)) {
                log.warn("[webplay-ws] 拒绝非法目标端口 uri={}", session.getUri());
                session.close(CloseStatus.POLICY_VIOLATION.withReason("port not allowed"));
                return;
            }
            Socket socket = new Socket();
            try {
                socket.setTcpNoDelay(true);
                socket.setKeepAlive(true);
                socket.connect(new InetSocketAddress("127.0.0.1", port), CONNECT_TIMEOUT_MS);
            } catch (IOException ex) {
                try { socket.close(); } catch (IOException ignored) {}
                log.warn("[webplay-ws] 连接本机游戏端口 127.0.0.1:{} 失败: {}", port, ex.getMessage());
                session.close(CloseStatus.SERVER_ERROR.withReason("upstream connect failed"));
                return;
            }
            sockets.put(session.getId(), socket);
            // 避免浏览器端并发写入缓冲触发异常
            session.setBinaryMessageSizeLimit(4 * 1024 * 1024);

            Thread.ofVirtual().name("webplay-ws-pump-" + port + "-" + session.getId()).start(() -> pumpTcpToWs(session, socket, port));
        }

        @Override
        protected void handleBinaryMessage(WebSocketSession session, BinaryMessage message) throws Exception {
            Socket socket = sockets.get(session.getId());
            if (socket == null || socket.isClosed()) {
                return;
            }
            ByteBuffer payload = message.getPayload();
            int len = payload.remaining();
            if (len <= 0) return;
            byte[] buf = new byte[len];
            payload.get(buf);
            try {
                OutputStream out = socket.getOutputStream();
                out.write(buf);
                out.flush();
            } catch (IOException ex) {
                closeQuietly(session, socket, CloseStatus.NORMAL);
            }
        }

        @Override
        public void afterConnectionClosed(WebSocketSession session, CloseStatus status) {
            Socket socket = sockets.remove(session.getId());
            if (socket != null) {
                try { socket.close(); } catch (IOException ignored) {}
            }
        }

        @Override
        public void handleTransportError(WebSocketSession session, Throwable exception) {
            Socket socket = sockets.remove(session.getId());
            if (socket != null) {
                try { socket.close(); } catch (IOException ignored) {}
            }
        }

        private void pumpTcpToWs(WebSocketSession session, Socket socket, int port) {
            byte[] buf = new byte[READ_BUF_SIZE];
            try (InputStream in = socket.getInputStream()) {
                while (session.isOpen() && !socket.isClosed()) {
                    int n = in.read(buf);
                    if (n < 0) break;
                    if (n == 0) continue;
                    synchronized (session) {
                        if (!session.isOpen()) break;
                        session.sendMessage(new BinaryMessage(buf, 0, n, true));
                    }
                }
            } catch (IOException ignored) {
                // 对端正常断开或会话关闭
            } catch (Exception ex) {
                log.debug("[webplay-ws] 端口 {} 转发结束: {}", port, ex.getMessage());
            } finally {
                closeQuietly(session, socket, CloseStatus.NORMAL);
            }
        }

        private void closeQuietly(WebSocketSession session, Socket socket, CloseStatus status) {
            sockets.remove(session.getId());
            if (socket != null) {
                try { socket.close(); } catch (IOException ignored) {}
            }
            if (session.isOpen()) {
                try { session.close(status); } catch (IOException ignored) {}
            }
        }

        private Integer resolveTargetPort(URI uri) {
            if (uri == null) return null;
            String path = uri.getPath();
            if ("/ws/bridge".equals(path)) {
                String q = uri.getQuery();
                if (q == null || q.isBlank()) {
                    return props.getBridge().getPorts().isEmpty() ? 7001 : props.getBridge().getPorts().getFirst();
                }
                for (String kv : q.split("&")) {
                    if (kv.startsWith("port=")) {
                        try {
                            return Integer.parseInt(kv.substring(5).trim());
                        } catch (NumberFormatException e) {
                            return null;
                        }
                    }
                }
                return null;
            }
            if (path != null && path.startsWith("/ws/channel/")) {
                String tail = path.substring("/ws/channel/".length()).trim();
                try {
                    return Integer.parseInt(tail);
                } catch (NumberFormatException e) {
                    return null;
                }
            }
            return null;
        }

        private boolean isAllowedPort(int port) {
            if (props.getBridge().getPorts().contains(port)) return true;
            for (ServerConfigService.ChannelConfig c : config.channels()) {
                if (c.port() == port) return true;
            }
            return false;
        }
    }
}
