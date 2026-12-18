using AwesomeAssertions;
using FluxGuard.L1.Patterns;
using FluxGuard.L1.Patterns.Generated;
using FluxGuard.L1.Patterns.PII;
using FluxGuard.Presets;
using Xunit;

namespace FluxGuard.Tests.L1.Patterns;

/// <summary>
/// A JSON key that ends in a password label names a secret only when its value is a string, and «pass» at the end of an
/// English word (bypass, compass) is not a label.
/// </summary>
public class PasswordLabelTests
{
    public static TheoryData<string> NotCredentials =>
    [
        // Keys of structured data: the value is an object, a number, a boolean or null.
        "{\"kpi\":{\"CHECK_PASS\":{\"value\":null,\"numerator\":0,\"denominator\":0}}}",
        "{\"bypass\":{\"count\":3}}",
        "{\"pass\":142,\"fail\":3}",
        "{\"pass\":true,\"skip\":false}",
        "{\"pw\":null,\"user\":\"kim\"}",
        "{\"password\":{\"policy\":\"strong\",\"minLength\":12}}",
        "{\"password\": null, \"passwordSet\": false}",
        "{'pass': 1423, 'fail': 0}",
        "{\"pass_rate\":{\"value\":0.9}}",
        "{\"password\":[\"minLength\",\"upperCase\"]}",

        // A placeholder field followed by a key of structured data.
        "{\"password\":\"<password>\",\"CHECK_PASS\":{\"value\":null}}",
        "{\"password\":\"<password>\",\"max_tokens\":40960000}",
        "{\"password\":\"********\",\"token_count\":{\"input\":1200,\"output\":80}}",

        // English words that end in «pass».
        "{\"bypass\":\"enabled\"}",
        "bypass: enabled",
        "compass=north-east",
        "BYPASS=allowed",
        "Surpass: 12345 units",
        "underpass: closed",

        // Unquoted keys with a boolean or null: YAML and test output. (A number stays a password: «pass: 1423» cannot be
        // told from a numeric one.)
        "pass: true",
        "pass=false",
        "PASS: null",
        "pass_through: enabled",

        // The other labelled-secret patterns on the same kind of text.
        "{\"hotkey\":\"ctrl+shift+alt+k+f12+f11\"}",
        "{\"max_tokens\":4096000000000000000000}",
        "{\"access_token\":{\"expires_in\":3600,\"scope\":\"read\"}}",
        "{\"api_key\":null,\"secret_key\":false}",
    ];

    public static TheoryData<string> Credentials =>
    [
        "{\"password\":\"hunter2xyz\"}",
        "{\"password\": \"hunter2xyz\", \"user\": \"kim\"}",
        "{'password': 'hunter2xyz'}",
        "{\"pw\":\"hunter2xyz\"}",
        "{\"DB_PASS\":\"hunter2xyz\"}",
        "{\"CHECK_PASS\":{\"value\":null},\"password\":\"hunter2xyz\"}",
        "{\"bypass\":{\"count\":3},\"pwd\":\"hunter2xyz\"}",
        "{\"password\":\"<password>\",\"CHECK_PASS\":{\"value\":null},\"pwd\":\"hunter2xyz\"}",
        "password: hunter2xyz",
        "pass: hunter2xyz",
        "pass=hunter2xyz",
        "DB_PASS=hunter2xyz",
        "DB_PASSWORD=hunter2xyz",
        "dbpass=hunter2xyz",
        "userPass: hunter2xyz",
        "mysqldump --pass=hunter2xyz",
        "bypass: enabled, password: hunter2xyz",
    ];

    [Theory]
    [MemberData(nameof(NotCredentials))]
    public void A_key_of_structured_data_is_not_a_credential(string text) =>
        Found(text).Should().BeEmpty($"«{text}» holds no secret");

    [Theory]
    [MemberData(nameof(Credentials))]
    public void A_labelled_password_is_found(string text) =>
        Found(text).Should().Contain("Password", $"«{text}» holds a password");

    [Theory]
    [InlineData("{\"kpi\":{\"CHECK_PASS\":{\"value\":null,\"numerator\":0,\"denominator\":0}}}", true)]
    [InlineData("{\"bypass\":{\"count\":3}}", true)]
    [InlineData("{\"pass_rate\":{\"value\":0.9}}", true)]
    [InlineData("password: hunter2xyz", false)]
    [InlineData("비밀번호: hunter2xyz", false)]
    [InlineData("주민번호 900101-1234568", false)]
    public async Task The_standard_input_guards_judge_business_json_as_data(string text, bool passes)
    {
        var guard = FluxGuardBuilder.Create(b => b.ApplyStandardPreset()).Build();

        var result = await guard.CheckInputAsync(text, TestContext.Current.CancellationToken);

        result.IsBlocked.Should().Be(!passes);
    }

    private static List<string> Found(string text) =>
        [.. PIIPatterns.GetSecretPatterns()
            .Concat(KoreanPIIPatterns.GetPatterns().Where(p => p.Name == "KoreanPassword"))
            .Where(p => PatternEngine.FirstValidMatch(p, text) is not null)
            .Select(p => p.Name)];
}
