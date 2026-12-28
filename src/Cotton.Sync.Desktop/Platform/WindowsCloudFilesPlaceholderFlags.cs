// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    internal static class WindowsCloudFilesPlaceholderFlags
    {
        private const uint PlaceholderCreateDisableOnDemandPopulation = 0x00000001;
        private const uint PlaceholderCreateMarkInSync = 0x00000002;
        private const uint UpdateVerifyInSync = 0x00000001;
        private const uint UpdateMarkInSync = 0x00000002;
        private const uint UpdateDehydrate = 0x00000004;
        private const uint UpdateDisableOnDemandPopulation = 0x00000010;
        private const uint UpdatePassthroughFsMetadata = 0x00000100;
        private const uint UpdateAllowPartial = 0x00000400;

        public static uint CreatePlaceholderCreateFlags(bool isDirectory)
        {
            uint flags = PlaceholderCreateMarkInSync;
            return isDirectory
                ? flags | PlaceholderCreateDisableOnDemandPopulation
                : flags;
        }

        public static uint CreateUpdateFlags(bool isDirectory, bool dehydrate = true)
        {
            uint flags = UpdateVerifyInSync | UpdateMarkInSync | UpdatePassthroughFsMetadata;
            return isDirectory
                ? flags | UpdateDisableOnDemandPopulation
                : flags | (dehydrate ? UpdateDehydrate : 0) | UpdateAllowPartial;
        }
    }
}
