using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RebornFrame.GameData
{
    /// <summary>
    /// 插件接收已经解开的预制体。看不到 AssetBundle 的字节。
    /// </summary>
    public interface IGameDataPrefabReceiver
    {
        /// <summary>收下一条预制体。</summary>
        /// <param name="key">数据包条目键加上预制体在包内的路径。</param>
        /// <param name="prefab">预制体。不是字节。</param>
        void AcceptPrefab(string key, GameObject prefab);
    }

    /// <summary>
    /// 从数据包里的 AssetBundle 条目解开预制体，交给粒子或动画插件。
    /// 插件还没有 AcceptPrefab 时，这一条会被跳过，字节也不会交出去。
    /// </summary>
    public static class GameDataBundles
    {
        static readonly Dictionary<string, IGameDataPrefabReceiver> Receivers =
            new Dictionary<string, IGameDataPrefabReceiver>();

        /// <summary>为 false 时不再按插件类型查找 AcceptPrefab。测试用来模拟插件还没有接收接口。</summary>
        public static bool LookupPlugins = true;

        /// <summary>显式指定某个 kind 的接收方。传 null 就改回按插件上的 AcceptPrefab 查找。</summary>
        public static void SetReceiver(string kind, IGameDataPrefabReceiver receiver)
        {
            if (string.IsNullOrEmpty(kind))
            {
                return;
            }

            if (receiver == null)
            {
                Receivers.Remove(kind);
            }
            else
            {
                Receivers[kind] = receiver;
            }
        }

        /// <summary>读数据包，把其中的粒子和动画 AssetBundle 解开并分发预制体。</summary>
        public static bool TryDeliver(string path, out string error)
        {
            if (!GameDataFile.TryLoad(path, out var content, out error))
            {
                return false;
            }

            return TryDeliver(content, out error);
        }

        /// <summary>把已经读出的数据包里的 AssetBundle 条目解开并分发预制体。</summary>
        public static bool TryDeliver(GameDataContent content, out string error)
        {
            error = null;
            if (content == null)
            {
                error = "没有数据包。";
                return false;
            }

            for (int i = 0; i < content.Entries.Count; i++)
            {
                var entry = content.Entries[i];
                if (entry == null || !IsBundleKind(entry.Kind))
                {
                    continue;
                }

                var receiver = FindReceiver(entry.Kind);
                if (receiver == null)
                {
                    continue;
                }

                AssetBundle bundle;
                try
                {
                    bundle = entry.Data == null || entry.Data.Length == 0
                        ? null
                        : AssetBundle.LoadFromMemory(entry.Data);
                }
                catch (Exception)
                {
                    bundle = null;
                }

                if (bundle == null)
                {
                    error = entry.Key + "：这份 AssetBundle 没有读出来。";
                    return false;
                }

                try
                {
                    var names = bundle.GetAllAssetNames();
                    var loaded = new List<GameDataLoadedPrefab>(names.Length);
                    for (int n = 0; n < names.Length; n++)
                    {
                        var prefab = bundle.LoadAsset<GameObject>(names[n]);
                        if (prefab == null)
                        {
                            continue;
                        }

                        loaded.Add(new GameDataLoadedPrefab(names[n], prefab));
                    }

                    DeliverPrefabs(entry.Kind, entry.Key, loaded, receiver);
                }
                finally
                {
                    bundle.Unload(false);
                }
            }

            return true;
        }

        /// <summary>把已经取出的预制体按包内路径交给接收方。测试和不经字节加载的路径都走这里。</summary>
        public static void DeliverPrefabs(string kind, string bundleKey, IReadOnlyList<GameDataLoadedPrefab> prefabs)
        {
            DeliverPrefabs(kind, bundleKey, prefabs, FindReceiver(kind));
        }

        /// <summary>条目是不是要解开的粒子或动画 AssetBundle。</summary>
        public static bool IsBundleKind(string kind)
        {
            return kind == GameDataKinds.ParticlesBundle || kind == GameDataKinds.AnimationBundle;
        }

        /// <summary>包内资源路径变成预制体键的后半段，和编辑器里的规则相同。</summary>
        public static string PrefabSuffix(string assetPath)
        {
            var text = (assetPath ?? "").Replace('\\', '/');
            const string prefix = "assets/";
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(prefix.Length);
            }

            var extension = System.IO.Path.GetExtension(text);
            if (extension.Length > 0 && extension.Length < text.Length)
            {
                text = text.Substring(0, text.Length - extension.Length);
            }

            return text.Trim('/');
        }

        static void DeliverPrefabs(
            string kind,
            string bundleKey,
            IReadOnlyList<GameDataLoadedPrefab> prefabs,
            IGameDataPrefabReceiver receiver)
        {
            if (receiver == null || prefabs == null || string.IsNullOrEmpty(bundleKey))
            {
                return;
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < prefabs.Count; i++)
            {
                var prefab = prefabs[i].Prefab;
                if (prefab == null)
                {
                    continue;
                }

                var suffix = PrefabSuffix(prefabs[i].AssetPath);
                if (suffix.Length == 0)
                {
                    suffix = "prefab";
                }

                var unique = suffix;
                var number = 2;
                while (!used.Add(unique))
                {
                    unique = suffix + "-" + number;
                    number++;
                }

                receiver.AcceptPrefab(bundleKey + "/" + unique, prefab);
            }
        }

        static IGameDataPrefabReceiver FindReceiver(string kind)
        {
            if (!string.IsNullOrEmpty(kind) && Receivers.TryGetValue(kind, out var receiver))
            {
                return receiver;
            }

            if (!LookupPlugins)
            {
                return null;
            }

            var reflected = ReflectReceiver(kind);
            if (reflected != null && !string.IsNullOrEmpty(kind))
            {
                Receivers[kind] = reflected;
            }

            return reflected;
        }

        static IGameDataPrefabReceiver ReflectReceiver(string kind)
        {
            string typeName = null;
            if (kind == GameDataKinds.ParticlesBundle)
            {
                typeName = "RebornFrame.Spell.Particles.ParticleSpellTracks";
            }
            else if (kind == GameDataKinds.AnimationBundle)
            {
                typeName = "RebornFrame.Spell.Animation.AnimationSpellTracks";
            }

            if (typeName == null)
            {
                return null;
            }

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                var type = assemblies[i].GetType(typeName, false);
                if (type == null)
                {
                    continue;
                }

                var method = type.GetMethod(
                    "AcceptPrefab",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(string), typeof(GameObject) },
                    null);
                if (method == null)
                {
                    return null;
                }

                return new ReflectedReceiver(method);
            }

            return null;
        }

        sealed class ReflectedReceiver : IGameDataPrefabReceiver
        {
            readonly MethodInfo _method;

            public ReflectedReceiver(MethodInfo method)
            {
                _method = method;
            }

            public void AcceptPrefab(string key, GameObject prefab)
            {
                _method.Invoke(null, new object[] { key, prefab });
            }
        }
    }

    /// <summary>从 AssetBundle 里取出的一条预制体，还没拼接收键。</summary>
    public readonly struct GameDataLoadedPrefab
    {
        public readonly string AssetPath;
        public readonly GameObject Prefab;

        public GameDataLoadedPrefab(string assetPath, GameObject prefab)
        {
            AssetPath = assetPath ?? "";
            Prefab = prefab;
        }
    }
}
