using Cotton.Sync.Desktop.Platform;
using NUnit.Framework;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    [TestFixture]
    public class WindowsCloudFilesNativeApiAbiTests
    {
        [Test]
        public void NativeCloudFilesStructsMatchCfapiLayout()
        {
            Assert.DoesNotThrow(WindowsCloudFilesNativeApi.ValidateNativeAbiLayout);
        }

        [Test]
        public void ConnectSyncRootRequestsFullCallbackPaths()
        {
            WindowsCloudFilesNativeApi.CfConnectFlags flags = WindowsCloudFilesNativeApi.GetConnectFlags();

            Assert.That(
                flags,
                Is.EqualTo(
                    WindowsCloudFilesNativeApi.CfConnectFlags.RequireProcessInfo
                    | WindowsCloudFilesNativeApi.CfConnectFlags.RequireFullFilePath
                    | WindowsCloudFilesNativeApi.CfConnectFlags.BlockSelfImplicitHydration));
        }

        [Test]
        public void SyncRootUsesProgressiveHydrationForVirtualFiles()
        {
            Assert.That(
                WindowsCloudFilesNativeApi.GetDefaultHydrationPolicyPrimary(),
                Is.EqualTo(WindowsCloudFilesNativeApi.CfHydrationPolicyPrimary.Progressive));
        }

        [Test]
        public void PinStateUsesRequiredReadDataAccess()
        {
            Assert.That(
                WindowsCloudFilesNativeApi.GetPinStateDesiredAccess(),
                Is.EqualTo(WindowsCloudFilesNativeApi.FileDesiredAccess.ReadData));
        }

        [Test]
        public void InSyncStateUsesWriteDataAccess()
        {
            Assert.That(
                WindowsCloudFilesNativeApi.GetInSyncStateDesiredAccess(),
                Is.EqualTo(WindowsCloudFilesNativeApi.FileDesiredAccess.WriteData));
        }

        [Test]
        public void CloudOperationFailuresUseCloudFileStatusRange()
        {
            Assert.That(
                WindowsCloudFilesTransferData.StatusUnsuccessful,
                Is.EqualTo(unchecked((int)0xC000CF12)));
            Assert.That(
                WindowsCloudFilesAckDehydrateData.StatusUnsuccessful,
                Is.EqualTo(unchecked((int)0xC000CF12)));
        }
    }
}
