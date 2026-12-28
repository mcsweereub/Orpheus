using Orpheus.Services;
using Xunit;

namespace Orpheus.Tests;

public class BackupSyncTests
{
    // A OneDrive folder that has been moved somewhere with an unrelated name, so only the variable gives it away.
    static readonly string?[] Roots = [@"D:\Cloud\", null, ""];

    [Theory]
    [InlineData(@"D:\Cloud")]
    [InlineData(@"d:\cloud\Backups")]
    [InlineData("D:/Cloud/Backups")]
    [InlineData(@"C:\Users\sam\OneDrive\Backups")]
    [InlineData(@"C:\Users\sam\OneDrive - Contoso Ltd")]
    [InlineData(@"C:\Users\sam\Dropbox\Orpheus")]
    [InlineData(@"C:\Users\sam\Dropbox (Contoso)\Orpheus")]
    [InlineData(@"C:\Users\sam\Contoso Dropbox\Sam")]
    [InlineData(@"C:\Users\sam\Google Drive\Backups")]
    [InlineData(@"G:\My Drive\Backups")]
    [InlineData(@"G:\Shared drives\Team")]
    [InlineData(@"C:\Users\sam\iCloudDrive")]
    public void A_synced_folder_is_recognised(string folder) => Assert.True(BackupService.IsCloudSynced(folder, Roots));

    [Theory]
    [InlineData(@"C:\Users\sam\AppData\Roaming\Orpheus\backups")]
    [InlineData(@"D:\Cloudy\Backups")]
    [InlineData(@"E:\Backups")]
    [InlineData(@"C:\Code\OneDriveTools\backups")]
    [InlineData(@"C:\Users\sam\Dropbox-export")]
    public void A_local_folder_is_not(string folder) => Assert.False(BackupService.IsCloudSynced(folder, Roots));
}
