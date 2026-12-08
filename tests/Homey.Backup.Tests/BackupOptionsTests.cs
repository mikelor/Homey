using Homey.Backup;

namespace Homey.Backup.Tests;

public class BackupOptionsTests
{
    [Fact]
    public void The_default_store_is_a_local_folder_and_backups_are_off()
    {
        var options = new BackupOptions();
        Assert.Equal("folder", options.Store);
        Assert.False(options.Enabled);
    }
}
