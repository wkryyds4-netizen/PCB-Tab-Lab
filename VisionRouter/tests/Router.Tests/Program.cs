using System.Runtime.CompilerServices;
using System.Text;

namespace Router.Tests;

internal static partial class Regression
{
    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        (string Name, Action Run)[] cases =
            [.. ImageCases(), .. RegistrationCases(), .. RecipeCases(), .. GeometryCases(), .. CardCases(), .. CycleCases(), .. PlatformCases(), .. UShapeCases(), .. ManualMarkCases(),
             .. Photo04Cases(), .. Editing04Cases(), .. Calibration04Cases(), .. Motion04Cases(),
             .. Production04Cases(), .. Bridge04Cases()];
        int failed = 0;
        foreach (var test in cases)
        {
            try
            {
                // A controller deadlock should fail the run without leaving a pipeline waiting forever.
                await Task.Run(test.Run).WaitAsync(TimeSpan.FromSeconds(20));
                Console.WriteLine($"PASS  {test.Name}");
            }
            catch (TimeoutException ex)
            {
                Console.Error.WriteLine($"TIMEOUT  {test.Name}{Environment.NewLine}{ex}");
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL  {test.Name}{Environment.NewLine}{ex}");
                failed++;
            }
        }
        Console.WriteLine($"通过 {cases.Length - failed}/{cases.Length}，失败 {failed}");
        return failed == 0 && cases.Length > 0 ? 0 : 1;
    }

    private static void Check(bool condition, string? note = null,
        [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
            throw new InvalidOperationException($"{expression}  {note}");
    }

    private static void Near(double expected, double actual, double tolerance = 1e-7,
        [CallerArgumentExpression(nameof(actual))] string? expression = null)
    {
        Check(double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance,
            $"{expression}  预期 {expected:G15} ± {tolerance:G2}，实际 {actual:G15}");
    }

    private static T Reject<T>(Action attempt,
        [CallerArgumentExpression(nameof(attempt))] string? expression = null) where T : Exception
    {
        try
        {
            attempt();
        }
        catch (T ex)
        {
            Check(!string.IsNullOrWhiteSpace(ex.Message), "拒绝时应提供原因");
            return ex;
        }
        throw new InvalidOperationException($"应抛出 {typeof(T).Name}  {expression}");
    }
}
