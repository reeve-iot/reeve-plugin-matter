using System.Linq;

namespace Reeve.Plugins.Matter;

internal static class MatterSetupCodeHelpers
{
    private const string QrCodePrefix = "MT:";

    private const int ShortManualCodeLength = 11;
    private const int LongManualCodeLength = 21;

    public static bool IsValidSetupPayload(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var trimmed = code.Trim();

        if (trimmed.StartsWith(QrCodePrefix, System.StringComparison.Ordinal)) return true;

        return ValidateManualCode(trimmed);
    }

    public static bool ValidateManualCode(string code)
    {
        if (code.Length is not (ShortManualCodeLength or LongManualCodeLength)) return false;
        if (!code.All(static c => c is >= '0' and <= '9')) return false;
        return ValidateVerhoeff(code);
    }

    private static readonly int[][] D =
    [
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9],
        [1, 2, 3, 4, 0, 6, 7, 8, 9, 5],
        [2, 3, 4, 0, 1, 7, 8, 9, 5, 6],
        [3, 4, 0, 1, 2, 8, 9, 5, 6, 7],
        [4, 0, 1, 2, 3, 9, 5, 6, 7, 8],
        [5, 9, 8, 7, 6, 0, 4, 3, 2, 1],
        [6, 5, 9, 8, 7, 1, 0, 4, 3, 2],
        [7, 6, 5, 9, 8, 2, 1, 0, 4, 3],
        [8, 7, 6, 5, 9, 3, 2, 1, 0, 4],
        [9, 8, 7, 6, 5, 4, 3, 2, 1, 0],
    ];

    private static readonly int[][] P =
    [
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9],
        [1, 5, 7, 6, 2, 8, 3, 0, 9, 4],
        [5, 8, 0, 3, 7, 9, 6, 1, 4, 2],
        [8, 9, 1, 6, 0, 4, 3, 5, 2, 7],
        [9, 4, 5, 3, 1, 2, 6, 8, 7, 0],
        [4, 2, 8, 6, 5, 7, 3, 9, 0, 1],
        [2, 7, 9, 3, 8, 0, 6, 4, 1, 5],
        [7, 0, 4, 6, 9, 1, 3, 2, 5, 8],
    ];

    public static bool ValidateVerhoeff(string digits)
    {
        var check = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[digits.Length - 1 - i] - '0';
            check = D[check][P[i % 8][digit]];
        }
        return check == 0;
    }
}
