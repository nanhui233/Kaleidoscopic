using System;
using System.Text;
using Kaleidoscopic.Syncs;

namespace Kaleidoscopic.Syncs.Packets {
    // ========== 基类 ==========
    [Serializable]
    public abstract class Packet {
        // 保留 clazz 字段以兼容旧代码，但不用于序列化
        public string clazz => GetType().Name;
    }

    public abstract class ClientBoundPacket : Packet {
        public abstract byte TypeId { get; }
        public abstract byte[] Serialize();
    }

    public abstract class ServerBoundPacket : Packet {
        public abstract byte TypeId { get; }
        public abstract void Deserialize(byte[] data);
        public abstract void Process();
    }

    // ========== 二进制序列化辅助工具 ==========
    public static class PacketSerializer {
        // 写入 uint32（大端序）
        public static void WriteUInt32(byte[] buffer, ref int offset, uint value) {
            buffer[offset++] = (byte)(value >> 24);
            buffer[offset++] = (byte)(value >> 16);
            buffer[offset++] = (byte)(value >> 8);
            buffer[offset++] = (byte)value;
        }

        // 读取 uint32（大端序）
        public static uint ReadUInt32(byte[] data, ref int offset) {
            uint value = (uint)((data[offset++] << 24) | (data[offset++] << 16) | (data[offset++] << 8) | data[offset++]);
            return value;
        }

        // 写入 int32
        public static void WriteInt32(byte[] buffer, ref int offset, int value) {
            WriteUInt32(buffer, ref offset, (uint)value);
        }

        // 读取 int32
        public static int ReadInt32(byte[] data, ref int offset) {
            return (int)ReadUInt32(data, ref offset);
        }

        // 写入 float（使用 BitConverter，大端序转换）
        public static void WriteFloat(byte[] buffer, ref int offset, float value) {
            byte[] bytes = BitConverter.GetBytes(value);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(bytes);
            Buffer.BlockCopy(bytes, 0, buffer, offset, 4);
            offset += 4;
        }

        // 读取 float
        public static float ReadFloat(byte[] data, ref int offset) {
            byte[] bytes = new byte[4];
            Buffer.BlockCopy(data, offset, bytes, 0, 4);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(bytes);
            offset += 4;
            return BitConverter.ToSingle(bytes, 0);
        }

        // 写入 bool（1字节）
        public static void WriteBool(byte[] buffer, ref int offset, bool value) {
            buffer[offset++] = (byte)(value ? 1 : 0);
        }

        // 读取 bool
        public static bool ReadBool(byte[] data, ref int offset) {
            return data[offset++] != 0;
        }

        // 写入字符串：长度(uint32) + UTF8字节
        public static void WriteString(byte[] buffer, ref int offset, string value) {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
            WriteUInt32(buffer, ref offset, (uint)bytes.Length);
            Buffer.BlockCopy(bytes, 0, buffer, offset, bytes.Length);
            offset += bytes.Length;
        }

        // 读取字符串
        public static string ReadString(byte[] data, ref int offset) {
            uint len = ReadUInt32(data, ref offset);
            if (len == 0) return "";
            if (len > int.MaxValue) throw new InvalidOperationException("字符串长度过大");
            string result = Encoding.UTF8.GetString(data, offset, (int)len);
            offset += (int)len;
            return result;
        }
    }

    // ========== 具体 Packet 实现 ==========

    // 类型 ID 分配（0x01~0xFE，0x00 和 0xFF 保留）
    public static class PacketTypeId {
        public const byte VlanChanged = 0x01;
        public const byte PlayerSync = 0x02;
        public const byte EnemySync = 0x03;
        public const byte OtherPlayersSync = 0x04;
        public const byte OtherEnemiesSync = 0x05;
    }

    [Serializable]
    public class ClientBoundVlanChangedPacket : ClientBoundPacket {
        public int vlan;

        public override byte TypeId => PacketTypeId.VlanChanged;

        public override byte[] Serialize() {
            byte[] buffer = new byte[4]; // int32
            int offset = 0;
            PacketSerializer.WriteInt32(buffer, ref offset, vlan);
            return buffer;
        }
    }

    [Serializable]
    public class ClientBoundPlayerSyncPacket : ClientBoundPacket {
        public PlayerInfo info;

        public override byte TypeId => PacketTypeId.PlayerSync;

        public override byte[] Serialize() {
            // 序列化 PlayerInfo 所有字段
            // 估算大小：字符串(4+实际长度) + 多个 float/int/bool
            // 为简化，动态计算
            byte[] buffer = new byte[1024]; // 预分配足够大，最后截断
            int offset = 0;
            WritePlayerInfo(buffer, ref offset, info);
            byte[] result = new byte[offset];
            Array.Copy(buffer, 0, result, 0, offset);
            return result;
        }

        private void WritePlayerInfo(byte[] buf, ref int off, PlayerInfo p) {
            PacketSerializer.WriteString(buf, ref off, p.playerName);
            PacketSerializer.WriteFloat(buf, ref off, p.x);
            PacketSerializer.WriteFloat(buf, ref off, p.y);
            PacketSerializer.WriteFloat(buf, ref off, p.ax);
            PacketSerializer.WriteFloat(buf, ref off, p.ay);
            PacketSerializer.WriteFloat(buf, ref off, p.vx);
            PacketSerializer.WriteFloat(buf, ref off, p.vy);
            PacketSerializer.WriteInt32(buf, ref off, p.frameIndex);
            PacketSerializer.WriteInt32(buf, ref off, p.sequenceAim);
            PacketSerializer.WriteString(buf, ref off, p.poseTitle);
            PacketSerializer.WriteString(buf, ref off, p.characterTitle);
            PacketSerializer.WriteString(buf, ref off, p.caneName);
            PacketSerializer.WriteFloat(buf, ref off, p.hp);
            PacketSerializer.WriteFloat(buf, ref off, p.hpmax);
            PacketSerializer.WriteFloat(buf, ref off, p.mp);
            PacketSerializer.WriteFloat(buf, ref off, p.mpmax);
            PacketSerializer.WriteInt32(buf, ref off, p.curMgKindInt);
            PacketSerializer.WriteInt32(buf, ref off, p.aimInt);
            PacketSerializer.WriteFloat(buf, ref off, p.curMgReduceMp);
            PacketSerializer.WriteFloat(buf, ref off, p.skillMpHold);
        }
    }

    [Serializable]
    public class ClientBoundEnemySyncPacket : ClientBoundPacket {
        public EnemyInfo[] enemyInfos;

        public override byte TypeId => PacketTypeId.EnemySync;

        public override byte[] Serialize() {
            // 先写入数组长度(int32)，再依次写入每个 EnemyInfo
            byte[] buffer = new byte[65536]; // 足够大
            int offset = 0;
            int count = enemyInfos?.Length ?? 0;
            PacketSerializer.WriteInt32(buffer, ref offset, count);
            if (enemyInfos != null) {
                foreach (var e in enemyInfos)
                    WriteEnemyInfo(buffer, ref offset, e);
            }
            byte[] result = new byte[offset];
            Array.Copy(buffer, 0, result, 0, offset);
            return result;
        }

        private void WriteEnemyInfo(byte[] buf, ref int off, EnemyInfo e) {
            PacketSerializer.WriteInt32(buf, ref off, e.frameIndex);
            PacketSerializer.WriteInt32(buf, ref off, e.sequenceAim);
            PacketSerializer.WriteString(buf, ref off, e.poseTitle);
            PacketSerializer.WriteString(buf, ref off, e.characterTitle);
            PacketSerializer.WriteFloat(buf, ref off, e.x);
            PacketSerializer.WriteFloat(buf, ref off, e.y);
            PacketSerializer.WriteFloat(buf, ref off, e.ax);
            PacketSerializer.WriteFloat(buf, ref off, e.ay);
            PacketSerializer.WriteFloat(buf, ref off, e.vx);
            PacketSerializer.WriteFloat(buf, ref off, e.vy);
            PacketSerializer.WriteFloat(buf, ref off, e.scaleX);
            PacketSerializer.WriteFloat(buf, ref off, e.scaleY);
            PacketSerializer.WriteFloat(buf, ref off, e.rotationR);
            PacketSerializer.WriteString(buf, ref off, e.name);
            PacketSerializer.WriteString(buf, ref off, e.key);
            PacketSerializer.WriteFloat(buf, ref off, e.hp);
            PacketSerializer.WriteFloat(buf, ref off, e.hpmax);
            PacketSerializer.WriteFloat(buf, ref off, e.mp);
            PacketSerializer.WriteFloat(buf, ref off, e.mpmax);
            PacketSerializer.WriteInt32(buf, ref off, e.aimInt);
        }
    }

    [Serializable]
    public class ServerBoundOtherPlayersSyncPacket : ServerBoundPacket {
        public PlayerInfo[] otherPlayers;

        public override byte TypeId => PacketTypeId.OtherPlayersSync;

        public override void Deserialize(byte[] data) {
            int offset = 0;
            int count = PacketSerializer.ReadInt32(data, ref offset);
            otherPlayers = new PlayerInfo[count];
            for (int i = 0; i < count; i++) {
                otherPlayers[i] = ReadPlayerInfo(data, ref offset);
            }
        }

        private PlayerInfo ReadPlayerInfo(byte[] data, ref int off) {
            return new PlayerInfo {
                playerName = PacketSerializer.ReadString(data, ref off),
                x = PacketSerializer.ReadFloat(data, ref off),
                y = PacketSerializer.ReadFloat(data, ref off),
                ax = PacketSerializer.ReadFloat(data, ref off),
                ay = PacketSerializer.ReadFloat(data, ref off),
                vx = PacketSerializer.ReadFloat(data, ref off),
                vy = PacketSerializer.ReadFloat(data, ref off),
                frameIndex = PacketSerializer.ReadInt32(data, ref off),
                sequenceAim = PacketSerializer.ReadInt32(data, ref off),
                poseTitle = PacketSerializer.ReadString(data, ref off),
                characterTitle = PacketSerializer.ReadString(data, ref off),
                caneName = PacketSerializer.ReadString(data, ref off),
                hp = PacketSerializer.ReadFloat(data, ref off),
                hpmax = PacketSerializer.ReadFloat(data, ref off),
                mp = PacketSerializer.ReadFloat(data, ref off),
                mpmax = PacketSerializer.ReadFloat(data, ref off),
                curMgKindInt = PacketSerializer.ReadInt32(data, ref off),
                aimInt = PacketSerializer.ReadInt32(data, ref off),
                curMgReduceMp = PacketSerializer.ReadFloat(data, ref off),
                skillMpHold = PacketSerializer.ReadFloat(data, ref off)
            };
        }

        public override void Process() {
            MultiHandler.otherPlayers = otherPlayers;
        }
    }

    [Serializable]
    public class ServerBoundOtherEnemiesSyncPacket : ServerBoundPacket {
        public EnemyInfo[] otherEnemies;

        public override byte TypeId => PacketTypeId.OtherEnemiesSync;

        public override void Deserialize(byte[] data) {
            int offset = 0;
            int count = PacketSerializer.ReadInt32(data, ref offset);
            otherEnemies = new EnemyInfo[count];
            for (int i = 0; i < count; i++) {
                otherEnemies[i] = ReadEnemyInfo(data, ref offset);
            }
        }

        private EnemyInfo ReadEnemyInfo(byte[] data, ref int off) {
            return new EnemyInfo {
                frameIndex = PacketSerializer.ReadInt32(data, ref off),
                sequenceAim = PacketSerializer.ReadInt32(data, ref off),
                poseTitle = PacketSerializer.ReadString(data, ref off),
                characterTitle = PacketSerializer.ReadString(data, ref off),
                x = PacketSerializer.ReadFloat(data, ref off),
                y = PacketSerializer.ReadFloat(data, ref off),
                ax = PacketSerializer.ReadFloat(data, ref off),
                ay = PacketSerializer.ReadFloat(data, ref off),
                vx = PacketSerializer.ReadFloat(data, ref off),
                vy = PacketSerializer.ReadFloat(data, ref off),
                scaleX = PacketSerializer.ReadFloat(data, ref off),
                scaleY = PacketSerializer.ReadFloat(data, ref off),
                rotationR = PacketSerializer.ReadFloat(data, ref off),
                name = PacketSerializer.ReadString(data, ref off),
                key = PacketSerializer.ReadString(data, ref off),
                hp = PacketSerializer.ReadFloat(data, ref off),
                hpmax = PacketSerializer.ReadFloat(data, ref off),
                mp = PacketSerializer.ReadFloat(data, ref off),
                mpmax = PacketSerializer.ReadFloat(data, ref off),
                aimInt = PacketSerializer.ReadInt32(data, ref off)
            };
        }

        public override void Process() {
            SyncPatcherEnemies.enemyInfos = otherEnemies;
        }
    }

    // 数据类定义（保持不变，但需要确保字段可读写）
    [Serializable]
    public class PlayerInfo {
        public string playerName;
        public float x, y;
        public float ax, ay;
        public float vx, vy;
        public int frameIndex;
        public int sequenceAim;
        public string poseTitle;
        public string characterTitle;
        public string caneName;
        public float hp, hpmax;
        public float mp, mpmax;
        public int curMgKindInt;
        public int aimInt;
        public float curMgReduceMp;
        public float skillMpHold;
    }

    [Serializable]
    public class EnemyInfo {
        public int frameIndex;
        public int sequenceAim;
        public string poseTitle;
        public string characterTitle;
        public float x, y;
        public float ax, ay;
        public float vx, vy;
        public float scaleX, scaleY;
        public float rotationR;
        public string name;
        public string key;
        public float hp, hpmax;
        public float mp, mpmax;
        public int aimInt;
    }
}
