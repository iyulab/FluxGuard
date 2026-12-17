using AwesomeAssertions;
using FluxGuard.Configuration;
using FluxGuard.Core;
using FluxGuard.L1.Guards.Streaming;
using FluxGuard.L1.Patterns;
using FluxGuard.L1.Patterns.Generated;
using FluxGuard.L1.Patterns.PII;
using FluxGuard.Presets;
using Xunit;

namespace FluxGuard.Tests.L1.Patterns;

/// <summary>A question about the format of a secret holds no secret; a value that only resembles a placeholder still does.</summary>
public class SecretPlaceholderTests
{
    public static TheoryData<string> Placeholders =>
    [
        "형식이 postgres://<user>:<password>@<host>:5432/<db> 인가요?",
        "postgres://USER:PASSWORD@HOST/DB 예시가 문서에 있어요",
        "연결 문자열 형식이 postgres://user:password@host:5432/db 맞나요?",
        "mongodb://${MONGO_USER}:${MONGO_PASSWORD}@mongo:27017 로 환경변수를 쓰면 되나요?",
        "redis://:****@redis:6379 처럼 가려서 로그에 찍혀요",
        "amqp://guest:guest@localhost:5672 기본 계정이 안 먹어요",
        "postgresql://postgres:[YOUR-PASSWORD]@db.example.com:5432/postgres",
        "git clone https://YOUR_ACCESS_TOKEN@git.example.com/org/repo",
        "postgres://app:pa****rd@db01/app",
        "GET /v1/items?api_key=YOUR_API_KEY 자리에 무엇을 넣나요",
        "GET /v1/items?access_token={access_token}&page=2",
        "GET /v1/items?token=xxxxxxxx",
        "{\"password\": \"<비밀번호>\"} 로 쓰면 되나요?",
        "{\"password\":\"<password>\",\"user\":\"kim\"}",
        "{\"username\":\"string\",\"password\":\"string\"}",
        "{\"password\":\"********\",\"pwd\":\"[REDACTED]\"}",
        "Server=db;User Id=sa;Password=<your password>;Encrypt=True",
        "Server=db;Password=****;Encrypt=True",
        "Server=db;Password={0};Encrypt=True",
        "PGPASSWORD=$DB_PASSWORD psql -h db01",
        "set password=%DB_PASSWORD%",
        "password: ${{secrets.DB_PASSWORD}}",
        "password=changeme 를 바꾸라고 나와요",
        "api_key: YOUR_API_KEY_GOES_HERE_KEY",
        "api_key = \"xxxxxxxxxxxxxxxxxxxxxxxx\"",
        "client_secret=your-client-secret",
        "Authorization: Bearer YOUR_ACCESS_TOKEN",
        "Authorization: Bearer <token> 형식 맞나요?",
        "비밀번호: <비밀번호> 로 적나요",
        "비밀번호: ********",
        "비밀번호: \"your password\"",
        "OPENAI_API_KEY=sk-xxxxxxxxxxxxxxxxxxxxxxxx",
        "api_key: sk-proj-" + new string('x', 24),
        "https://ghp_xxxxxxxxxxxxxxxxxxxx@git.example.com/org/repo",
        "access_key_id=AKIA" + new string('X', 16),
        "postgresql://myuser:mypassword@localhost:5432/mydb",
        "Authorization: Bearer your_jwt_token",
        "WHERE password = :password",
        "WHERE password = @password",
        "password: ${env:DB_PASSWORD}",
        "password: {{.Values.db.password}}",
        "PGPASSWORD=$(cat /run/secrets/pg) psql",
        "{\"password\": \"<your password>\", \"user\": \"kim\"}",
        "{\"password\":\"****\",\"token\":\"<your token>\"}",
        "mongodb://user:password@h1:27017,h2:27017/db?authSource=admin",
    ];

    public static TheoryData<string> Secrets =>
    [
        "postgres://user:Secret123@db01:5432/app",
        "postgres://<user>:Secret123@db01:5432/app",
        "postgres://app:${DB_PASSWORD:-Secret123}@db01/app",
        "postgres://app:password123@db01/app",
        "postgres://app:$ecret99@db01/app",
        "https://fake-token-000:x-oauth-basic@git.example.com/org/repo",
        "GET /v1/items?api_key=ABCD1234EFGH5678",
        "GET /v1/items?api_key=YOUR_API_KEY_9f8a7b6c",
        "{\"password\":\"P@ssw0rd!2026\"}",
        "{\"password\":\"<password>\",\"pwd\":\"Secret123\"}",
        "{\"password\":\"<password>\",\"a\":1,\"password\":\"Secret123\"}",
        "Server=db;Password=****;Pwd=Secret123;",
        "password=****,Secret123",
        "password: password: Secret123",
        "password=password=Secret123",
        "password=<S3cret9x>",
        "password=<0a1b2c3d4e5f>",
        "password=xxxxSecret123",
        "password=Password!",
        "password=Secret123****",
        "password=Secret123 password=<password>",
        "password=<password> password=Secret123",
        "Authorization: Bearer 0123456789abcdef",
        "비밀번호: Secret123",
        "비밀번호: ****;비밀번호:Secret123",
        "client_secret=7f3a0000fake0000",
        "mysql://root:Password@123@db01:3306/app",
        "postgres://u:Secret@2026@host",
        "postgres://u:password@h1,postgres://u:Secret123@h2",
        "https://password@Secret123@git.example.com/org/repo",
        "password=\"Secret Key 2026!\"",
        "password: 'Default Admin 2026'",
        "password=\"Secret Key",
        "비밀번호: \"Secret Key 1\"",
        "{\"password\":\"<password>\",\"pwd\":\"Secret Key 1\"}",
        "{\"password\":\"<password>\",\"token\":\"fake0123456789abcdefghijklmnop\"}",
        "{\"password\":\"<password>\",\"user\":\"kim\",\"secret\":\"fake0123456789\"}",
        "Password=****;Pwd=ab;",
    ];

    [Theory]
    [MemberData(nameof(Placeholders))]
    public void A_placeholder_is_not_a_secret(string text) =>
        Found(text).Should().BeEmpty($"«{text}» holds no secret");

    [Theory]
    [MemberData(nameof(Secrets))]
    public void A_secret_next_to_or_shaped_like_a_placeholder_is_found(string text) =>
        Found(text).Should().NotBeEmpty($"«{text}» holds a secret");

    [Theory]
    [InlineData("postgres://USER:PASSWORD@HOST/DB", true)]
    [InlineData("postgres://<user>:<password>@<host>:5432/<db>", true)]
    [InlineData("{\"password\": \"<password>\"}", true)]
    [InlineData("postgres://app:Secret123@db01/app", false)]
    public async Task The_standard_input_guards_let_a_placeholder_through(string text, bool passes)
    {
        var guard = FluxGuardBuilder.Create(b => b.ApplyStandardPreset()).Build();

        var result = await guard.CheckInputAsync(text, TestContext.Current.CancellationToken);

        result.IsBlocked.Should().Be(!passes);
    }

    [Theory]
    [InlineData("connect with postgres://user:password@host/db", true)]
    [InlineData("password=<password> password=Secret123", false)]
    public async Task The_streaming_guard_uses_the_same_rule(string text, bool passes)
    {
        var validation = await new L1StreamingPIIGuard().ValidateFinalAsync(new GuardContext { OriginalInput = "q" }, text, TestContext.Current.CancellationToken);

        validation.Passed.Should().Be(passes);
    }

    /// <summary>One input without a space can hold as many fields as it likes; past a bound it is not a question about a format.</summary>
    [Fact]
    public void A_text_of_many_placeholder_fields_is_judged_without_recursion()
    {
        var text = string.Concat(Enumerable.Repeat("pw=<a>,", 18_000));

        Found(text).Should().Contain("Password");
    }

    /// <summary>The patterns give up after a second, so a run that backtracks throws here.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("pass_")]
    [InlineData("x-")]
    [InlineData("A_")]
    [InlineData("\u00A0")]
    public void A_long_run_of_placeholder_words_is_judged_in_time(string word)
    {
        var value = string.Concat(Enumerable.Repeat(word, 120 / word.Length)) + "#";

        SecretPlaceholder.IsPlaceholder(value).Should().BeFalse();
    }

    private static List<string> Found(string text) =>
        [.. PIIPatterns.GetSecretPatterns()
            .Concat(KoreanPIIPatterns.GetPatterns().Where(p => p.Name == "KoreanPassword"))
            .Where(p => PatternEngine.FirstValidMatch(p, text) is not null)
            .Select(p => p.Name)];
}
