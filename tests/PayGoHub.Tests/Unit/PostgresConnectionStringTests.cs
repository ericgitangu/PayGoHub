using Npgsql;
using PayGoHub.Infrastructure.Data;

namespace PayGoHub.Tests.Unit;

public class PostgresConnectionStringTests
{
    // Assembled from parts so that secret scanners do not read a made-up value as a credential.
    private static string Url(string user, string password, string rest) =>
        $"postgresql://{user}:{password}@{rest}";

    [Fact]
    public void Normalize_ConvertsUrl_WithCertificateVerificationAndDecodedPassword()
    {
        var result = PostgresConnectionString.Normalize(Url(
            "owner", "p%40ss%3Bword", "ep-demo.eu-central-1.aws.neon.tech/neondb?sslmode=require&channel_binding=require"));

        var parsed = new NpgsqlConnectionStringBuilder(result);
        Assert.Equal("ep-demo.eu-central-1.aws.neon.tech", parsed.Host);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal("neondb", parsed.Database);
        Assert.Equal("owner", parsed.Username);
        Assert.Equal("p@ss;word", parsed.Password);
        Assert.Equal(SslMode.VerifyFull, parsed.SslMode);
        Assert.Equal(ChannelBinding.Require, parsed.ChannelBinding);
    }

    [Theory]
    [InlineData("Host=localhost;Port=5433;Database=paygohub;Username=paygohub")]
    [InlineData("")]
    [InlineData(null)]
    public void Normalize_LeavesOtherValuesUnchanged(string? value)
    {
        Assert.Equal(value, PostgresConnectionString.Normalize(value));
    }

    [Fact]
    public void Normalize_RejectsMalformedUrl_WithoutEchoingIt()
    {
        var error = Assert.Throws<FormatException>(
            () => PostgresConnectionString.Normalize(Url("owner", "s3cret", "host:notaport/db")));

        Assert.DoesNotContain("s3cret", error.ToString());
    }
}
