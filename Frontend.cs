using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Configuration;
using Kaleidoscopic.Core;
using Kaleidoscopic.Syncs.Packets;

namespace Kaleidoscopic.Syncs {
    public static class Frontend {
        private const byte MAGIC = 0x55;

        private static UdpClient _udpClient;
        private static CancellationTokenSource _cts;
        private static bool _isReconnecting = false;
        private static bool _intentionalStop = true;

        public static string Url {
            get {
                ConfigEntry<string> multiServer = GeneralConfigs.multiServer;
                return (multiServer != null ? multiServer.Value : null) ?? "";
            }
        }

        public static bool IsConnected => _udpClient != null && _udpClient.Client != null && _udpClient.Client.Connected;

        public static void Start() {
            if (!GeneralConfigs.multiEnabled.Value) {
                KLogger.info(new object[] { "多人联机在配置中未启用，跳过 UDP 连接。" });
                _intentionalStop = true;
                return;
            }
            _intentionalStop = false;
            ConnectInternal();
        }

        private static void ConnectInternal() {
            if (IsConnected) return;

            try {
                string targetUrl = string.IsNullOrEmpty(Url) ? "127.0.0.1:25560" : Url;
                KLogger.info(new object[] { "正在初始化 UDP 通道至 " + targetUrl + "..." });
                string[] parts = targetUrl.Split(':');
                string host = parts[0];
                int port = (parts.Length > 1) ? int.Parse(parts[1]) : 25560;

                _udpClient = new UdpClient();
                _cts = new CancellationTokenSource();
                _udpClient.Connect(host, port);
                KLogger.info(new object[] { "UDP 通道绑定成功，准备收发数据。" });
                _isReconnecting = false;

                // 在后台线程运行循环，避免警告 CS4014
                _ = Task.Run(ReceiveLoop);
                _ = Task.Run(SendLoop);
            } catch (Exception e) {
                KLogger.error(new object[] { "UDP 初始化失败: " + e.Message });
                HandleDisconnect();
            }
        }

        private static async Task SendLoop() {
            UdpClient client = _udpClient;
            CancellationTokenSource cts = _cts;
            if (client == null || cts == null) return;

            try {
                await Task.Run(async () => {
                    while (IsConnected && !cts.Token.IsCancellationRequested) {
                        ClientBoundPacket packet = Dispatcher.TakePacketToSend(cts.Token);
                        byte[] content = packet.Serialize();
                        ushort totalLen = (ushort)(1 + content.Length);   // 类型ID(1) + 内容长度
                        if (totalLen < content.Length + 1) // 溢出检查（内容超过 65534 字节会溢出）
                        {
                            KLogger.error(new object[] { "包总长度超过 65535，无法发送" });
                            continue;
                        }
                        byte[] sendBuffer = new byte[1 + 2 + 1 + content.Length]; // 魔数1 + 长度2 + 类型ID1 + 内容
                        int offset = 0;
                        sendBuffer[offset++] = MAGIC;
                        sendBuffer[offset++] = (byte)(totalLen >> 8);   // 高字节
                        sendBuffer[offset++] = (byte)totalLen;          // 低字节
                        sendBuffer[offset++] = packet.TypeId;
                        if (content.Length > 0)
                            Buffer.BlockCopy(content, 0, sendBuffer, offset, content.Length);

                        await client.SendAsync(sendBuffer, sendBuffer.Length);
                    }
                }, cts.Token);
            } catch (OperationCanceledException) { } catch (Exception e) {
                if (!cts.Token.IsCancellationRequested) {
                    KLogger.error(new object[] { "发送循环异常: " + e.Message });
                    HandleDisconnect();
                }
            }
        }

        private static async Task ReceiveLoop() {
            UdpClient client = _udpClient;
            CancellationTokenSource cts = _cts;
            if (client == null || cts == null) return;

            try {
                while (IsConnected && !cts.Token.IsCancellationRequested) {
                    UdpReceiveResult result = await client.ReceiveAsync();
                    byte[] raw = result.Buffer;

                    if (raw.Length < 4) continue;   // 最小长度：魔数1 + 长度2 + 类型ID1 = 4
                    if (raw[0] != MAGIC) continue;

                    ushort totalLen = (ushort)((raw[1] << 8) | raw[2]);   // 读取2字节大端序长度
                    if (raw.Length < 3 + totalLen) continue;             // 3 = 魔数1 + 长度2

                    byte typeId = raw[3];
                    int contentLen = totalLen - 1;   // 扣除类型ID占用的1字节
                    if (contentLen < 0) continue;
                    byte[] content = new byte[contentLen];
                    if (contentLen > 0)
                        Buffer.BlockCopy(raw, 4, content, 0, contentLen); // 内容从索引4开始

                    Dispatcher.Received(typeId, content);
                }
            } catch (ObjectDisposedException) { } catch (SocketException) {
                if (!cts.Token.IsCancellationRequested)
                    KLogger.warning(new object[] { "UDP 本地套接字异常，可能是网络中断。" });
            } catch (Exception e) {
                if (!cts.Token.IsCancellationRequested)
                    KLogger.warning(new object[] { "接收循环异常: " + e.Message });
            } finally {
                if (!_intentionalStop && !cts.Token.IsCancellationRequested)
                    HandleDisconnect();
            }
        }

        private static async void HandleDisconnect() {
            if (_intentionalStop) return;

            CleanUp();

            if (!GeneralConfigs.multiRetry.Value) {
                KLogger.info(new object[] { "断线重连已在配置中禁用。" });
                return;
            }

            if (_isReconnecting) return;
            _isReconnecting = true;

            while (!_intentionalStop && GeneralConfigs.multiRetry.Value && !IsConnected) {
                KLogger.warning(new object[] { "UDP 套接字已失效，将在 5 秒后尝试重置通道..." });
                await Task.Delay(5000);
                if (_intentionalStop || !GeneralConfigs.multiRetry.Value) break;

                try {
                    string targetUrl = string.IsNullOrEmpty(Url) ? "127.0.0.1:25560" : Url;
                    KLogger.info(new object[] { "正在尝试重新绑定至 " + targetUrl + "..." });
                    string[] parts = targetUrl.Split(':');
                    string host = parts[0];
                    int port = (parts.Length > 1) ? int.Parse(parts[1]) : 25560;

                    _udpClient = new UdpClient();
                    _cts = new CancellationTokenSource();
                    _udpClient.Connect(host, port);
                    KLogger.info(new object[] { "UDP 通道重置成功！" });

                    _ = Task.Run(ReceiveLoop);
                    _ = Task.Run(SendLoop);
                    break;
                } catch (Exception e) {
                    KLogger.error(new object[] { "通道重置失败: " + e.Message });
                    CleanUp();
                }
            }

            _isReconnecting = false;
        }

        public static void Stop() {
            _intentionalStop = true;
            CleanUp();
            KLogger.info(new object[] { "UDP 服务已手动停止。" });
        }

        private static void CleanUp() {
            if (_cts != null) {
                try { _cts.Cancel(); } catch { }
                _cts.Dispose();
                _cts = null;
            }
            if (_udpClient != null) {
                try { _udpClient.Close(); } catch { }
                _udpClient.Dispose();
                _udpClient = null;
            }
        }

        public static void Tick() {
            bool enabled = GeneralConfigs.multiEnabled.Value;
            if (enabled && _intentionalStop) {
                KLogger.info(new object[] { "检测到配置热更改：多人联机已启用，正在启动..." });
                Start();
            } else if (!enabled && !_intentionalStop) {
                KLogger.info(new object[] { "检测到配置热更改：多人联机已禁用，正在断开..." });
                Stop();
            }

            Dispatcher.handleAll();
        }
    }
}