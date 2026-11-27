using System;
using System.Collections.Generic;
using System.IO;
using Google.Protobuf;
using RebornFrame.Spell;

namespace RebornFrame.GameData
{
    /// <summary>
    /// 数据包属于游戏开发者还是模组。数值和 proto 里的 GameDataRole 一致。
    /// </summary>
    public enum GameDataRole
    {
        Unknown = 0,
        Game = 1,
        Mod = 2,
    }

    /// <summary>
    /// 已经约定的条目。新的资源种类继续用自己的 kind，不要在包外再放文件。
    /// </summary>
    public static class GameDataKinds
    {
        public const string SpellModuleKey = "spell-module";
        public const string SpellModule = "reborn.spell.module";

        /// <summary>粒子 AssetBundle。内容由 GameDataBundles 解开，插件只接收预制体。</summary>
        public const string ParticlesBundle = "reborn.particles.bundle";

        /// <summary>动画 AssetBundle。内容由 GameDataBundles 解开，插件只接收预制体。</summary>
        public const string AnimationBundle = "reborn.animation.bundle";
    }

    /// <summary>
    /// 游戏数据包头里的渲染插件位。数值是 1 左移对应轨道的本地编号。
    /// </summary>
    public static class GameDataRenderPlugins
    {
        public const uint Particles = 1u << 1;
        public const uint Vfx = 1u << 2;
        public const uint Spine = 1u << 4;
        public const uint Animation = 1u << 5;
        public const uint All = Particles | Vfx | Spine | Animation;
    }

    /// <summary>
    /// 模组管理器用来展示的条目信息。这里没有资源本体。
    /// </summary>
    public sealed class GameDataEntryInfo
    {
        public GameDataEntryInfo(string key, string kind, long length)
        {
            Key = key ?? "";
            Kind = kind ?? "";
            Length = length;
        }

        public string Key { get; }
        public string Kind { get; }
        public long Length { get; }
    }

    /// <summary>
    /// 数据包的身份和目录。ReadInfo 只读这一部分。
    /// </summary>
    public sealed class GameDataInfo
    {
        public int Format { get; internal set; }
        public string EditorVersion { get; internal set; } = "";
        public GameDataRole Role { get; internal set; }
        public string Name { get; internal set; } = "";
        public string Description { get; internal set; } = "";
        public string DirectoryName { get; internal set; } = "";
        public string ExportLocation { get; internal set; } = "";
        public string ModDirectory { get; internal set; } = "";
        public uint RenderPlugins { get; internal set; }
        public IReadOnlyList<GameDataEntryInfo> Entries { get; internal set; } = Array.Empty<GameDataEntryInfo>();

        public bool IsGame => Role == GameDataRole.Game;
        public bool IsMod => Role == GameDataRole.Mod;

        public GameDataEntryInfo FindKey(string key)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Key == key)
                {
                    return Entries[i];
                }
            }

            return null;
        }

        public GameDataEntryInfo FindKind(string kind)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Kind == kind)
                {
                    return Entries[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 写入数据包时的一条资源。
    /// </summary>
    public sealed class GameDataEntry
    {
        public GameDataEntry(string key, string kind, byte[] data)
        {
            Key = key ?? "";
            Kind = kind ?? "";
            Data = data ?? Array.Empty<byte>();
        }

        public string Key { get; }
        public string Kind { get; }
        public byte[] Data { get; }
    }

    /// <summary>
    /// 一份要写入的数据包，或者整包读出后的内容。
    /// </summary>
    public sealed class GameDataContent
    {
        public string EditorVersion { get; set; } = "";
        public GameDataRole Role { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string DirectoryName { get; set; } = "";
        public string ExportLocation { get; set; } = "";
        public string ModDirectory { get; set; } = "";
        public uint RenderPlugins { get; set; }
        public List<GameDataEntry> Entries { get; } = new List<GameDataEntry>();
    }

    /// <summary>
    /// 编辑器导出的单个数据包。技能模块和以后的资源都放在这个文件里。
    /// </summary>
    public static class GameDataFile
    {
        public const int CurrentFormat = 1;
        public const string Extension = ".bin";
        const int PrefixLength = 10;
        const int MaxHeaderLength = 32 * 1024 * 1024;

        public static void Write(string path, GameDataContent content)
        {
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Write(stream, content);
            }
        }

        public static void Write(Stream stream, GameDataContent content)
        {
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }

            if (content.Role != GameDataRole.Game && content.Role != GameDataRole.Mod)
            {
                throw new ArgumentException("数据包要标明是游戏开发者数据还是模组。", nameof(content));
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var located = new List<StoredEntry>(content.Entries.Count);
            ulong offset = 0;
            for (int i = 0; i < content.Entries.Count; i++)
            {
                var entry = content.Entries[i];
                if (entry == null || entry.Key.Length == 0)
                {
                    throw new ArgumentException("数据包条目需要名字。", nameof(content));
                }

                if (entry.Kind.Length == 0)
                {
                    throw new ArgumentException("数据包条目需要种类。", nameof(content));
                }

                if (!seen.Add(entry.Key))
                {
                    throw new ArgumentException("数据包里有重复的条目 " + entry.Key + "。", nameof(content));
                }

                var length = (ulong)entry.Data.LongLength;
                located.Add(new StoredEntry(entry.Key, entry.Kind, offset, length));
                offset += length;
            }

            var header = EncodeHeader(content, located);
            var prefix = new byte[PrefixLength];
            prefix[0] = (byte)'R';
            prefix[1] = (byte)'B';
            prefix[2] = (byte)'P';
            prefix[3] = (byte)'K';
            prefix[4] = (byte)CurrentFormat;
            prefix[5] = (byte)(CurrentFormat >> 8);
            prefix[6] = (byte)header.Length;
            prefix[7] = (byte)(header.Length >> 8);
            prefix[8] = (byte)(header.Length >> 16);
            prefix[9] = (byte)(header.Length >> 24);
            stream.Write(prefix, 0, prefix.Length);
            stream.Write(header, 0, header.Length);
            for (int i = 0; i < content.Entries.Count; i++)
            {
                var data = content.Entries[i].Data;
                if (data.Length > 0)
                {
                    stream.Write(data, 0, data.Length);
                }
            }
        }

        public static bool TryReadInfo(string path, out GameDataInfo info, out string error)
        {
            info = null;
            try
            {
                using (var stream = OpenRead(path))
                {
                    return TryReadInfo(stream, out info, out error);
                }
            }
            catch (Exception)
            {
                error = "这个文件不是游戏数据包。";
                return false;
            }
        }

        public static bool TryReadInfo(Stream stream, out GameDataInfo info, out string error)
        {
            info = null;
            if (!TryReadHeader(stream, out info, out _, out _, out error))
            {
                info = null;
                return false;
            }

            return true;
        }

        public static bool TryReadEntry(string path, string key, out byte[] data, out string error)
        {
            data = null;
            try
            {
                using (var stream = OpenRead(path))
                {
                    if (!TryReadHeader(stream, out _, out var payloadStart, out var stored, out error))
                    {
                        return false;
                    }

                    StoredEntry entry = null;
                    for (int i = 0; i < stored.Count; i++)
                    {
                        if (stored[i].Key == key)
                        {
                            entry = stored[i];
                            break;
                        }
                    }

                    if (entry == null)
                    {
                        error = "数据包里没有这个条目。";
                        return false;
                    }

                    return ReadStored(stream, payloadStart, entry, out data, out error);
                }
            }
            catch (Exception)
            {
                error = "这个文件不是游戏数据包。";
                return false;
            }
        }

        public static bool TryLoad(string path, out GameDataContent content, out string error)
        {
            content = null;
            try
            {
                using (var stream = OpenRead(path))
                {
                    if (!TryReadHeader(stream, out var info, out var payloadStart, out var stored, out error))
                    {
                        return false;
                    }

                    content = FromInfo(info);
                    for (int i = 0; i < stored.Count; i++)
                    {
                        if (!ReadStored(stream, payloadStart, stored[i], out var data, out error))
                        {
                            content = null;
                            return false;
                        }

                        content.Entries.Add(new GameDataEntry(stored[i].Key, stored[i].Kind, data));
                    }

                    return true;
                }
            }
            catch (Exception)
            {
                error = "这个文件不是游戏数据包。";
                content = null;
                return false;
            }
        }

        /// <summary>
        /// 读出技能模块。没有这一条，或者内容不是 SpellModuleData 时失败。
        /// </summary>
        public static bool TryReadSpellModule(string path, out SpellModuleData module, out string error)
        {
            module = null;
            if (!TryReadInfo(path, out var info, out error))
            {
                return false;
            }

            var entry = info.FindKind(GameDataKinds.SpellModule);
            if (entry == null)
            {
                error = "数据包里没有技能模块。";
                return false;
            }

            if (!TryReadEntry(path, entry.Key, out var data, out error))
            {
                return false;
            }

            try
            {
                module = SpellModuleData.Parser.ParseFrom(data);
                return true;
            }
            catch (Exception)
            {
                module = null;
                error = "数据包里的技能模块没能解析。";
                return false;
            }
        }

        static bool TryReadHeader(
            Stream stream,
            out GameDataInfo info,
            out long payloadStart,
            out List<StoredEntry> stored,
            out string error)
        {
            info = null;
            payloadStart = 0;
            stored = null;
            error = null;
            var prefix = new byte[PrefixLength];
            if (!ReadExactly(stream, prefix, PrefixLength))
            {
                error = "这个文件不是游戏数据包。";
                return false;
            }

            if (prefix[0] != (byte)'R' || prefix[1] != (byte)'B' || prefix[2] != (byte)'P' || prefix[3] != (byte)'K')
            {
                error = "这个文件不是游戏数据包。";
                return false;
            }

            int format = prefix[4] | (prefix[5] << 8);
            if (format != CurrentFormat)
            {
                error = "这个数据包的格式版本无法读取。";
                return false;
            }

            int headerLength = prefix[6] | (prefix[7] << 8) | (prefix[8] << 16) | (prefix[9] << 24);
            if (headerLength < 0 || headerLength > MaxHeaderLength)
            {
                error = "数据包头无法读取。";
                return false;
            }

            var header = new byte[headerLength];
            if (headerLength > 0 && !ReadExactly(stream, header, headerLength))
            {
                error = "数据包头不完整。";
                return false;
            }

            payloadStart = PrefixLength + headerLength;
            if (!DecodeHeader(header, format, out info, out stored, out error))
            {
                return false;
            }

            if (!stream.CanSeek)
            {
                return true;
            }

            var payloadLength = stream.Length - payloadStart;
            if (payloadLength < 0 || !RangesFit(stored, (ulong)payloadLength))
            {
                error = "数据包条目超出了文件范围。";
                info = null;
                stored = null;
                return false;
            }

            return true;
        }

        static bool ReadStored(Stream stream, long payloadStart, StoredEntry entry, out byte[] data, out string error)
        {
            data = null;
            error = null;
            if (entry.Length > int.MaxValue)
            {
                error = "数据包条目太大。";
                return false;
            }

            if (!stream.CanSeek)
            {
                error = "无法定位数据包条目。";
                return false;
            }

            stream.Seek(payloadStart + (long)entry.Offset, SeekOrigin.Begin);
            data = new byte[(int)entry.Length];
            if (data.Length > 0 && !ReadExactly(stream, data, data.Length))
            {
                data = null;
                error = "数据包条目不完整。";
                return false;
            }

            return true;
        }

        static bool RangesFit(List<StoredEntry> stored, ulong payloadLength)
        {
            for (int i = 0; i < stored.Count; i++)
            {
                var entry = stored[i];
                if (entry.Offset > payloadLength || entry.Length > payloadLength - entry.Offset)
                {
                    return false;
                }
            }

            return true;
        }

        static byte[] EncodeHeader(GameDataContent content, List<StoredEntry> stored)
        {
            var stream = new MemoryStream();
            var output = new CodedOutputStream(stream);
            WriteString(output, 1, content.EditorVersion);
            output.WriteTag(2, WireFormat.WireType.Varint);
            output.WriteInt32((int)content.Role);
            WriteString(output, 3, content.Name);
            WriteString(output, 4, content.Description);
            WriteString(output, 5, content.DirectoryName);
            WriteString(output, 6, content.ExportLocation);
            WriteString(output, 7, content.ModDirectory);
            if (content.RenderPlugins != 0)
            {
                output.WriteTag(9, WireFormat.WireType.Varint);
                output.WriteUInt32(content.RenderPlugins);
            }

            for (int i = 0; i < stored.Count; i++)
            {
                output.WriteTag(8, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(EncodeEntry(stored[i]));
            }

            output.Flush();
            return stream.ToArray();
        }

        static ByteString EncodeEntry(StoredEntry entry)
        {
            var stream = new MemoryStream();
            var output = new CodedOutputStream(stream);
            WriteString(output, 1, entry.Key);
            WriteString(output, 2, entry.Kind);
            output.WriteTag(3, WireFormat.WireType.Varint);
            output.WriteUInt64(entry.Offset);
            output.WriteTag(4, WireFormat.WireType.Varint);
            output.WriteUInt64(entry.Length);
            output.Flush();
            return ByteString.CopyFrom(stream.ToArray());
        }

        static void WriteString(CodedOutputStream output, int field, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            output.WriteTag(field, WireFormat.WireType.LengthDelimited);
            output.WriteString(value);
        }

        static bool DecodeHeader(byte[] header, int format, out GameDataInfo info, out List<StoredEntry> stored, out string error)
        {
            info = new GameDataInfo { Format = format };
            stored = new List<StoredEntry>();
            error = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var input = new CodedInputStream(header);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    switch (WireFormat.GetTagFieldNumber(tag))
                    {
                        case 1:
                            info.EditorVersion = input.ReadString();
                            break;
                        case 2:
                            info.Role = (GameDataRole)input.ReadInt32();
                            break;
                        case 3:
                            info.Name = input.ReadString();
                            break;
                        case 4:
                            info.Description = input.ReadString();
                            break;
                        case 5:
                            info.DirectoryName = input.ReadString();
                            break;
                        case 6:
                            info.ExportLocation = input.ReadString();
                            break;
                        case 7:
                            info.ModDirectory = input.ReadString();
                            break;
                        case 9:
                            info.RenderPlugins = input.ReadUInt32();
                            break;
                        case 8:
                            if (!DecodeEntry(input.ReadBytes(), out var entry, out error))
                            {
                                info = null;
                                stored = null;
                                return false;
                            }

                            if (!seen.Add(entry.Key))
                            {
                                error = "数据包里有重复的条目。";
                                info = null;
                                stored = null;
                                return false;
                            }

                            stored.Add(entry);
                            break;
                        default:
                            input.SkipLastField();
                            break;
                    }
                }
            }
            catch (Exception)
            {
                error = "数据包头不完整。";
                info = null;
                stored = null;
                return false;
            }

            if (info.Role != GameDataRole.Game && info.Role != GameDataRole.Mod)
            {
                error = "数据包没有标明是游戏数据还是模组。";
                info = null;
                stored = null;
                return false;
            }

            var listed = new GameDataEntryInfo[stored.Count];
            for (int i = 0; i < stored.Count; i++)
            {
                listed[i] = new GameDataEntryInfo(stored[i].Key, stored[i].Kind, (long)stored[i].Length);
            }

            info.Entries = listed;
            return true;
        }

        static bool DecodeEntry(ByteString bytes, out StoredEntry entry, out string error)
        {
            entry = null;
            error = null;
            string key = "";
            string kind = "";
            ulong offset = 0;
            ulong length = 0;
            var input = new CodedInputStream(bytes.ToByteArray());
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1:
                        key = input.ReadString();
                        break;
                    case 2:
                        kind = input.ReadString();
                        break;
                    case 3:
                        offset = input.ReadUInt64();
                        break;
                    case 4:
                        length = input.ReadUInt64();
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }

            if (key.Length == 0)
            {
                error = "数据包条目缺少名字。";
                return false;
            }

            if (kind.Length == 0)
            {
                error = "数据包条目缺少种类。";
                return false;
            }

            if (length > long.MaxValue)
            {
                error = "数据包条目太大。";
                return false;
            }

            entry = new StoredEntry(key, kind, offset, length);
            return true;
        }

        static GameDataContent FromInfo(GameDataInfo info)
        {
            return new GameDataContent
            {
                EditorVersion = info.EditorVersion,
                Role = info.Role,
                Name = info.Name,
                Description = info.Description,
                DirectoryName = info.DirectoryName,
                ExportLocation = info.ExportLocation,
                ModDirectory = info.ModDirectory,
                RenderPlugins = info.RenderPlugins,
            };
        }

        static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                {
                    return false;
                }

                read += n;
            }

            return true;
        }

        sealed class StoredEntry
        {
            public StoredEntry(string key, string kind, ulong offset, ulong length)
            {
                Key = key;
                Kind = kind;
                Offset = offset;
                Length = length;
            }

            public string Key { get; }
            public string Kind { get; }
            public ulong Offset { get; }
            public ulong Length { get; }
        }
    }
}
