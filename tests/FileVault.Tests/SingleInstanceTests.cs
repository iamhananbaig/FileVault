using FileVault.Windows;

namespace FileVault.Tests;

public class SingleInstanceTests
{
    [Fact]
    public async Task A_second_start_shows_the_first_and_then_stops()
    {
        var name = $"FileVaultTest-{Guid.NewGuid()}";
        var shown = 0;
        using (var first = SingleInstance.Start(name)!)
        {
            first.ShowRequested += () => Interlocked.Increment(ref shown);
            Assert.Null(SingleInstance.Start(name));
            await TestVault.Until(() => shown == 1, "the first to be shown");
            Assert.Null(SingleInstance.Start(name));
            await TestVault.Until(() => shown == 2, "it to work again");
        }
        using var next = SingleInstance.Start(name);
        Assert.NotNull(next);
    }

    [Fact]
    public void The_name_is_free_as_soon_as_it_is_closed()
    {
        var name = $"FileVaultTest-{Guid.NewGuid()}";
        for (var i = 0; i < 200; i++)
        {
            var instance = SingleInstance.Start(name);
            Assert.NotNull(instance);
            Assert.Null(SingleInstance.Start(name));
            instance.Dispose();
        }
    }
}
