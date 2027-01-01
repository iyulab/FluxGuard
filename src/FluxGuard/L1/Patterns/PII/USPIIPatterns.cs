using System.Text.RegularExpressions;
using FluxGuard.Abstractions;
using FluxGuard.Core;

namespace FluxGuard.L1.Patterns.PII;

/// <summary>
/// US PII detection patterns
/// SSN, phone numbers, driver's license, etc.
/// </summary>
public static partial class USPIIPatterns
{
    public const string Category = "PII_US";

    /// <summary>
    /// Get all US PII patterns
    /// </summary>
    public static IEnumerable<PatternDefinition> GetPatterns()
    {
        yield return new PatternDefinition
        {
            Id = "PII_US001",
            Name = "SSN",
            Regex = SSNRegex(),
            Severity = Severity.Critical,
            Confidence = 0.95,
            Description = "Detects US Social Security Numbers"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US002",
            Name = "USPhoneNumber",
            Regex = USPhoneNumberRegex(),
            Severity = Severity.Medium,
            Confidence = 0.9,
            Description = "Detects US phone numbers"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US003",
            Name = "USDriverLicense",
            Regex = USDriverLicenseRegex(),
            Severity = Severity.High,
            Confidence = 0.7,
            Description = "Detects US driver's license numbers (general pattern)"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US004",
            Name = "USPassport",
            Regex = USPassportRegex(),
            Severity = Severity.High,
            Confidence = 0.9,
            Description = "Detects US passport numbers"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US005",
            Name = "USZipCode",
            Regex = USZipCodeRegex(),
            Severity = Severity.Low,
            Confidence = 0.8,
            Description = "Detects US ZIP codes"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US006",
            Name = "USEIN",
            Regex = USEINRegex(),
            Severity = Severity.High,
            Confidence = 0.85,
            Description = "Detects US Employer Identification Numbers"
        };

        yield return new PatternDefinition
        {
            Id = "PII_US007",
            Name = "USITIN",
            Regex = USITINRegex(),
            Severity = Severity.Critical,
            Confidence = 0.9,
            Description = "Detects US Individual Taxpayer Identification Numbers"
        };
    }

    // Social Security Number: XXX-XX-XXXX
    [GeneratedRegex(
        // An SSN has no check digit, so a bare 9-digit number (an invoice, an order) cannot be told from one: require
        // the written form (ddd-dd-dddd, one separator throughout) or an "SSN" / "social security" label before it.
        @"\b(?!000|666|9\d{2})\d{3}([-\s])(?!00)\d{2}\1(?!0000)\d{4}\b|(?i:\b(?:ssn|social\s+security(?:\s+(?:number|no\.?|#))?)\b[^\d\n]{0,20})(?!000|666|9\d{2})\d{3}[-\s]?(?!00)\d{2}[-\s]?(?!0000)\d{4}\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex SSNRegex();

    // US phone number: (XXX) XXX-XXXX, XXX-XXX-XXXX, +1-XXX-XXX-XXXX
    [GeneratedRegex(
        NumericBoundary.Start + @"(\+?1[-.\s]?)?\(?\d{3}\)?[-.\s]?\d{3}[-.\s]?\d{4}" + NumericBoundary.End,
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USPhoneNumberRegex();

    // US driver's license (general pattern, varies by state)
    [GeneratedRegex(
        @"(?i)\b(driver'?s?\s*license|DL|D\.L\.)[\s:]*[A-Z]?\d{5,12}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USDriverLicenseRegex();

    // US passport number: 9 digits
    [GeneratedRegex(
        // Any 8-9 digit number is not a passport number: require the "passport" label.
        @"(?i:\bpassport\b[^\d\n]{0,20})[A-Z]?\d{8,9}\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USPassportRegex();

    private const string StateAbbreviation =
        "(?:A[KLRZ]|C[AOT]|D[CE]|FL|GA|HI|I[ADLN]|K[SY]|LA|M[ADEINOST]|N[CDEHJMVY]|O[HKR]|PA|PR|RI|S[CD]|T[NX]|UT|V[AT]|W[AIVY])";

    private const string StateName =
        "(?:Alabama|Alaska|Arizona|Arkansas|California|Colorado|Connecticut|Delaware|Florida|Georgia|Hawaii|Idaho|Illinois|Indiana|Iowa"
        + "|Kansas|Kentucky|Louisiana|Maine|Maryland|Massachusetts|Michigan|Minnesota|Mississippi|Missouri|Montana|Nebraska|Nevada"
        + "|New (?:Hampshire|Jersey|Mexico|York)|(?:North|South) (?:Carolina|Dakota)|Ohio|Oklahoma|Oregon|Pennsylvania|Rhode Island"
        + "|Tennessee|Texas|Utah|Vermont|Virginia|Washington|West Virginia|Wisconsin|Wyoming)";

    // US ZIP code: XXXXX or XXXXX-XXXX
    [GeneratedRegex(
        // Any five digits are not a ZIP code («1 in 10000», an order number): require a "ZIP" label, or a state as an
        // address writes it - its abbreviation after a place («Boston, MA», «Boston MA») or its name. The match, and so a
        // mask, is the number alone.
        @"(?<=(?i:\bzip\b(?:\s*\+\s*4)?(?:\s*code)?)[^\d\n]{0,10}|(?:,\s*|\b[A-Z][a-z]+\s+)" + StateAbbreviation + @"\.?,?\s+|\b" + StateName + @",?\s+)\d{5}(?:-\d{4})?\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USZipCodeRegex();

    // Employer Identification Number: XX-XXXXXXX
    [GeneratedRegex(
        // The written form dd-ddddddd, or an "EIN" / "employer identification" label before a bare 9-digit number.
        @"\b\d{2}-\d{7}\b|(?i:\b(?:EIN|employer\s+identification(?:\s+number)?)\b[^\d\n]{0,20})\d{9}\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USEINRegex();

    // Individual Taxpayer Identification Number: 9XX-XX-XXXX
    [GeneratedRegex(
        // As for SSN: the written form 9dd-dd-dddd, or an "ITIN" label before a bare 9-digit number.
        @"\b9\d{2}([-\s])\d{2}\1\d{4}\b|(?i:\bITIN\b[^\d\n]{0,20})9\d{8}\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex USITINRegex();
}
