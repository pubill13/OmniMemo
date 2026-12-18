using Memoit.Services;
using Xunit;

namespace Memoit.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public void DataDirectoryWithOrWithoutTrailingSeparatorUsesTheSameInstance()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var first = new SingleInstance(directory);
        using var duplicate = new SingleInstance(directory + Path.DirectorySeparatorChar);
        using var isolated = new SingleInstance(Path.Combine(directory, "other"));
        Assert.True(first.IsFirst);
        Assert.False(duplicate.IsFirst);
        Assert.True(isolated.IsFirst);
    }
}
