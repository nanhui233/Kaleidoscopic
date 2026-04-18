using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Kaleidoscopic.Core;
using Kaleidoscopic.Syncs.Packets;

namespace Kaleidoscopic.Syncs {
    public static class Dispatcher {
        private static readonly BlockingCollection<ClientBoundPacket> _sendQueue = new BlockingCollection<ClientBoundPacket>();
        private static readonly ConcurrentQueue<ServerBoundPacket> _receiveQueue = new ConcurrentQueue<ServerBoundPacket>();
        private static readonly Dictionary<byte, Type> _serverPacketTypes = new Dictionary<byte, Type>();

        static Dispatcher() {
            foreach (Type type in Assembly.GetExecutingAssembly().GetTypes()) {
                if (typeof(ServerBoundPacket).IsAssignableFrom(type) && !type.IsAbstract) {
                    try {
                        var instance = (ServerBoundPacket)Activator.CreateInstance(type);
                        _serverPacketTypes[instance.TypeId] = type;
                    } catch (Exception e) {
                        KLogger.error(new object[] { $"注册包类型 {type.Name} 失败: {e.Message}" });
                    }
                }
            }
        }

        public static void send(ClientBoundPacket packet) {
            _sendQueue.Add(packet);
        }

        public static ClientBoundPacket TakePacketToSend(CancellationToken token) {
            return _sendQueue.Take(token);
        }

        public static void Received(byte typeId, byte[] content) {
            if (_serverPacketTypes.TryGetValue(typeId, out Type packetType)) {
                try {
                    var packet = (ServerBoundPacket)Activator.CreateInstance(packetType);
                    packet.Deserialize(content);
                    _receiveQueue.Enqueue(packet);
                } catch (Exception e) {
                    KLogger.error(new object[] { $"反序列化包类型 0x{typeId:X2} 失败: {e.Message}" });
                }
            } else {
                KLogger.warning(new object[] { $"未知的包类型 ID: 0x{typeId:X2}" });
            }
        }

        public static void handleAll() {
            while (_receiveQueue.TryDequeue(out ServerBoundPacket packet)) {
                try {
                    packet.Process();
                } catch (Exception e) {
                    KLogger.error(new object[] { $"处理包 {packet.GetType().Name} 时发生异常: {e.Message}" });
                }
            }
        }
    }
}