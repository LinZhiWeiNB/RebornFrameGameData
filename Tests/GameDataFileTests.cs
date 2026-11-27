using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Google.Protobuf;
using NUnit.Framework;
using RebornFrame.Spell;
using UnityEngine;

namespace RebornFrame.GameData.Tests
{
    public class GameDataFileTests
    {
        [Test]
        public void InfoDistinguishesGameAndModWithoutReadingEntries()
        {
            var module = new SpellModuleData();
            module.Attributes.Add(new AttributeDefinitionConfig { Id = 42 });
            var spine = Encoding.UTF8.GetBytes("spine-bytes");
            var content = Package(GameDataRole.Mod, "符文", "一套符文", "RunePack");
            content.Entries.Add(new GameDataEntry(GameDataKinds.SpellModuleKey, GameDataKinds.SpellModule, module.ToByteArray()));
            content.Entries.Add(new GameDataEntry("hero", "reborn.spine.skeleton", spine));

            var bytes = WriteToMemory(content);
            var payloadStart = HeaderEnd(bytes);
            var limited = new LimitedReadStream(bytes, payloadStart);
            Assert.IsTrue(GameDataFile.TryReadInfo(limited, out var info, out var error), error);
            Assert.IsTrue(info.IsMod);
            Assert.IsFalse(info.IsGame);
            Assert.AreEqual("符文", info.Name);
            Assert.AreEqual("一套符文", info.Description);
            Assert.AreEqual("RunePack", info.DirectoryName);
            Assert.AreEqual("1.0.0", info.EditorVersion);
            Assert.AreEqual(0u, info.RenderPlugins);
            Assert.AreEqual(2, info.Entries.Count);
            Assert.AreEqual(spine.Length, info.FindKey("hero").Length);
            Assert.AreEqual(payloadStart, limited.Position);
        }

        [Test]
        public void LoadKeepsSpellModuleAndExtraEntry()
        {
            var path = TempPath();
            try
            {
                var module = new SpellModuleData();
                module.Attributes.Add(new AttributeDefinitionConfig { Id = 99 });
                var content = Package(GameDataRole.Game, "游戏", "", "");
                content.ExportLocation = "/Games/Out";
                content.ModDirectory = "Mods";
                content.Entries.Add(new GameDataEntry(GameDataKinds.SpellModuleKey, GameDataKinds.SpellModule, module.ToByteArray()));
                content.Entries.Add(new GameDataEntry("hit", "reborn.audio.clip", new byte[] { 1, 2, 3 }));
                GameDataFile.Write(path, content);

                Assert.IsTrue(GameDataFile.TryReadInfo(path, out var info, out var error), error);
                Assert.IsTrue(info.IsGame);
                Assert.AreEqual("/Games/Out", info.ExportLocation);
                Assert.AreEqual("Mods", info.ModDirectory);
                Assert.IsTrue(GameDataFile.TryReadSpellModule(path, out var loaded, out error), error);
                Assert.AreEqual(99ul, loaded.Attributes[0].Id);
                Assert.IsTrue(GameDataFile.TryReadEntry(path, "hit", out var clip, out error), error);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, clip);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void RenderPluginMaskRoundTripsOnGamePackage()
        {
            var path = TempPath();
            try
            {
                var content = Package(GameDataRole.Game, "游戏", "", "");
                content.RenderPlugins = GameDataRenderPlugins.Particles | GameDataRenderPlugins.Spine;
                content.Entries.Add(new GameDataEntry(
                    GameDataKinds.SpellModuleKey,
                    GameDataKinds.SpellModule,
                    new SpellModuleData().ToByteArray()));
                GameDataFile.Write(path, content);

                Assert.IsTrue(GameDataFile.TryReadInfo(path, out var info, out var error), error);
                Assert.AreEqual(content.RenderPlugins, info.RenderPlugins);
                Assert.IsTrue(GameDataFile.TryLoad(path, out var loaded, out error), error);
                Assert.AreEqual(content.RenderPlugins, loaded.RenderPlugins);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void BundleDeliveryPassesPrefabsNotBytes()
        {
            var prefab = new GameObject("fireball");
            var other = new GameObject("idle");
            var received = new List<ReceivedPrefab>();
            try
            {
                GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, new RecordingReceiver(received));
                GameDataBundles.DeliverPrefabs(GameDataKinds.ParticlesBundle, "fx.ab", new[]
                {
                    new GameDataLoadedPrefab("assets/fx/fireball.prefab", prefab),
                    new GameDataLoadedPrefab("assets/idle.prefab", other),
                });

                Assert.AreEqual(2, received.Count);
                Assert.AreEqual("fx.ab/fx/fireball", received[0].Key);
                Assert.AreSame(prefab, received[0].Prefab);
                Assert.AreEqual("fx.ab/idle", received[1].Key);
                Assert.AreSame(other, received[1].Prefab);
            }
            finally
            {
                GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, null);
                UnityEngine.Object.DestroyImmediate(prefab);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void MissingAcceptInterfaceSkipsBundleBytes()
        {
            var content = Package(GameDataRole.Game, "游戏", "", "");
            content.Entries.Add(new GameDataEntry(
                GameDataKinds.SpellModuleKey,
                GameDataKinds.SpellModule,
                new SpellModuleData().ToByteArray()));
            content.Entries.Add(new GameDataEntry("click.ogg", "reborn.audio.clip", new byte[] { 9, 9 }));
            content.Entries.Add(new GameDataEntry("hero.ab", GameDataKinds.AnimationBundle, new byte[] { 1, 2, 3, 4 }));
            GameDataBundles.LookupPlugins = false;
            var received = new List<ReceivedPrefab>();
            GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, new RecordingReceiver(received));

            try
            {
                Assert.IsTrue(GameDataBundles.TryDeliver(content, out var error), error);
                Assert.AreEqual(0, received.Count);
            }
            finally
            {
                GameDataBundles.LookupPlugins = true;
                GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, null);
            }
        }

        [Test]
        public void BrokenBundleIsNotForwarded()
        {
            var content = Package(GameDataRole.Game, "游戏", "", "");
            content.Entries.Add(new GameDataEntry("fx.ab", GameDataKinds.ParticlesBundle, new byte[] { 1, 2, 3 }));
            var received = new List<ReceivedPrefab>();
            GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, new RecordingReceiver(received));
            try
            {
                Assert.IsFalse(GameDataBundles.TryDeliver(content, out var error));
                StringAssert.Contains("AssetBundle", error);
                Assert.AreEqual(0, received.Count);
            }
            finally
            {
                GameDataBundles.SetReceiver(GameDataKinds.ParticlesBundle, null);
            }
        }

        [Test]
        public void ForeignFileIsRejected()
        {
            var path = TempPath();
            try
            {
                File.WriteAllText(path, "not a package");
                Assert.IsFalse(GameDataFile.TryReadInfo(path, out _, out var error));
                Assert.AreEqual("这个文件不是游戏数据包。", error);
            }
            finally
            {
                File.Delete(path);
            }
        }

        static GameDataContent Package(GameDataRole role, string name, string description, string directory)
        {
            return new GameDataContent
            {
                EditorVersion = "1.0.0",
                Role = role,
                Name = name,
                Description = description,
                DirectoryName = directory,
            };
        }

        static byte[] WriteToMemory(GameDataContent content)
        {
            var stream = new MemoryStream();
            GameDataFile.Write(stream, content);
            return stream.ToArray();
        }

        static int HeaderEnd(byte[] bytes)
        {
            int headerLength = bytes[6] | (bytes[7] << 8) | (bytes[8] << 16) | (bytes[9] << 24);
            return 10 + headerLength;
        }

        static string TempPath()
        {
            return Path.Combine(Path.GetTempPath(), "reborn-gamedata-" + Guid.NewGuid().ToString("N") + ".bin");
        }

        sealed class ReceivedPrefab
        {
            public string Key;
            public GameObject Prefab;
        }

        sealed class RecordingReceiver : IGameDataPrefabReceiver
        {
            readonly List<ReceivedPrefab> _received;

            public RecordingReceiver(List<ReceivedPrefab> received)
            {
                _received = received;
            }

            public void AcceptPrefab(string key, GameObject prefab)
            {
                _received.Add(new ReceivedPrefab { Key = key, Prefab = prefab });
            }
        }

        sealed class LimitedReadStream : MemoryStream
        {
            readonly long _limit;

            public LimitedReadStream(byte[] bytes, long limit) : base(bytes, false)
            {
                _limit = limit;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Position >= _limit)
                {
                    throw new InvalidOperationException("读取越过了数据包头。");
                }

                var allowed = (int)Math.Min(count, _limit - Position);
                return base.Read(buffer, offset, allowed);
            }
        }
    }
}
