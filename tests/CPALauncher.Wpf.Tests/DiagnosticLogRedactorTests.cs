using CPALauncher.Services;
using Xunit;

namespace CPALauncher.Wpf.Tests;

public sealed class DiagnosticLogRedactorTests
{
    [Theory]
    [InlineData("stderr | Authorization: Bearer sample.123 status=401", "stderr | Authorization: *** status=401")]
    [InlineData("Proxy-Authorization: Basic dGVzdA==", "Proxy-Authorization: ***")]
    [InlineData("Cookie: sid=sample; auth=another", "Cookie: ***")]
    [InlineData("""{"cookie":"session=sample; auth=another","status":403}""", """{"cookie":***,"status":403}""")]
    [InlineData("X-Management-Key: sample", "X-Management-Key: ***")]
    [InlineData("""{"access_token":"foo\" bar","refreshToken":"baz","expires":123}""",
                """{"access_token":***,"refreshToken":***,"expires":123}""")]
    [InlineData("secret-key: 'two words' port=8317", "secret-key: *** port=8317")]
    [InlineData("""api-keys: ["one", "two"] port=8317""", "api-keys: *** port=8317")]
    [InlineData("refresh_token=\"truncated sample", "refresh_token=***")]
    [InlineData("GET /callback?code=sample&state=active&api_key=abc%2Fdef", "GET /callback?code=***&state=active&api_key=***")]
    [InlineData("socks5://sample:p%40ss@localhost:8316", "socks5://***@localhost:8316")]
    [InlineData("http://test@example.com:pass@localhost:8316", "http://***@localhost:8316")]
    [InlineData("failed for test+app@example.com (403)", "failed for *** (403)")]
    [InlineData("Bearer sample and sk-sample-key-1234 and eyJdemo.sample.signature", "*** and *** and ***")]
    public void Redact_PreservesDiagnosticContext(string line, string expected)
        => Assert.Equal(expected, DiagnosticLogRedactor.Redact(line));

    [Fact]
    public void Redact_HidesProfileNameAndKeepsConfigFile()
    {
        const string drive = "C:";
        foreach (var path in new[] { drive + @"\Users\Example User\config.yaml", drive + "/users/示例/config.yaml" })
        {
            var result = DiagnosticLogRedactor.Redact($"[launcher] 配置检查失败：{path}");
            Assert.Equal("[launcher] 配置检查失败：%USERPROFILE%/config.yaml", result.Replace('\\', '/'));
        }
    }

    [Fact]
    public void Redact_AlsoHidesUnlabelledManagementKeyAsLiteralText()
        => Assert.Equal("received *** twice ***", DiagnosticLogRedactor.Redact("received demo.$1 twice demo.$1", "demo.$1"));

    [Fact]
    public void MaskManagementKey_ShortLiteralKeyDoesNotDamageOrdinaryWords()
        => Assert.Equal("data=*** status=active", DiagnosticLogRedactor.MaskManagementKey("data=a status=active", "a"));

    [Fact]
    public void Redact_HidesLongTruncatedToken()
        => Assert.Equal("id_token=***", DiagnosticLogRedactor.Redact("id_token=\"" + new string('x', 100_000)));

    [Theory]
    [InlineData("[10:11:12] stdout | GET http://127.0.0.1:8317/v1/models status=200")]
    [InlineData("GET /v1/users/42 404")]
    [InlineData("[launcher] 已启动 CPA 进程，PID=1234")]
    [InlineData("[token] 已覆盖同名凭证：work.json")]
    [InlineData("token_count=123 tokens=456 code=401 error=invalid_api_key")]
    [InlineData("id=1234567890abcdef1234567890abcdef model=sample-1")]
    public void Redact_DoesNotHideOperationalDetails(string line)
        => Assert.Equal(line, DiagnosticLogRedactor.Redact(line));
}
