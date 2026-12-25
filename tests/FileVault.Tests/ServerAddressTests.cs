using FileVault.Core;

namespace FileVault.Tests;

public class ServerAddressTests
{
    [Theory]
    [InlineData("http://localhost:8000", "http://127.0.0.1:8000/")] // The name itself costs two seconds a connection.
    [InlineData(" https://vault.example.com/ ", "https://vault.example.com/")]
    public void Accepts_https_and_this_pc(string typed, string used) => Assert.Equal(used, ApiClient.ParseServer(typed).ToString());

    [Theory]
    [InlineData("http://vault.example.com")]
    [InlineData("http://localhost.example.com")]
    [InlineData("vault")]
    public void Refuses_anything_unprotected(string typed) => Assert.Throws<ApiException>(() => ApiClient.ParseServer(typed));
}
