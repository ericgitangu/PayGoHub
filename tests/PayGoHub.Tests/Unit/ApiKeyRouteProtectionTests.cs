using Microsoft.AspNetCore.Http;
using PayGoHub.Web.Middleware;
using Xunit;

namespace PayGoHub.Tests.Unit;

public class ApiKeyRouteProtectionTests
{
    [Theory]
    [InlineData("/api/sms/send")]
    [InlineData("/m2m/command")]
    [InlineData("/m2m/callback")]
    [InlineData("/sms/1/status")]
    [InlineData("/dlr/callback")]
    [InlineData("/send_short_message")]
    public void MachineRoutes_RequireApiKey(string path) =>
        Assert.True(ApiKeyAuthenticationMiddleware.RequiresApiKey(new PathString(path)));

    [Theory]
    [InlineData("/")]
    [InlineData("/health")]
    [InlineData("/api/health")]
    [InlineData("/api-docs")]
    public void PublicRoutes_DoNotRequireApiKey(string path) =>
        Assert.False(ApiKeyAuthenticationMiddleware.RequiresApiKey(new PathString(path)));
}
