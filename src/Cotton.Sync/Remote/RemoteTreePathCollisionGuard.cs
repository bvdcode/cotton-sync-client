using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.State;

namespace Cotton.Sync.Remote
{
    internal static class RemoteTreePathCollisionGuard
    {
        public static void RegisterObservedPath(Dictionary<string, string> observedChildPaths, string path)
        {
            string key = SyncPath.ToKey(path);
            if (observedChildPaths.TryGetValue(key, out string? existingPath))
            {
                throw new SyncPathCollisionException(existingPath, path);
            }

            observedChildPaths.Add(key, path);
        }

        public static void RegisterChildPaths(
            Dictionary<string, string> observedChildPaths,
            string parentPath,
            NodeContentDto children)
        {
            foreach (NodeDto childNode in children.Nodes)
            {
                string relativePath = RemoteTreePath.Combine(parentPath, childNode.Name);
                if (!SyncPathIgnoreRules.ShouldIgnore(relativePath))
                {
                    RegisterObservedPath(observedChildPaths, relativePath);
                }
            }

            foreach (NodeFileManifestDto file in children.Files)
            {
                string relativePath = RemoteTreePath.Combine(parentPath, file.Name);
                if (!SyncPathIgnoreRules.ShouldIgnore(relativePath))
                {
                    RegisterObservedPath(observedChildPaths, relativePath);
                }
            }
        }
    }
}
