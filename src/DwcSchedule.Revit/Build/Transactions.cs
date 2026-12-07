using Autodesk.Revit.DB;

namespace DwcSchedule.Revit.Build;

/// <summary>Transactions that never raise a dialog: warnings are dismissed, errors roll the transaction back.</summary>
internal static class Transactions
{
    /// <summary>Runs inside the open transaction of the caller, or inside an own one.</summary>
    public static T Run<T>(Document doc, string name, Func<T> action)
    {
        if (doc.IsModifiable) return action();
        using var transaction = new Transaction(doc, name);
        transaction.Start();
        var failures = new Quiet();
        var options = transaction.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(failures);
        options.SetForcedModalHandling(false);
        options.SetClearAfterRollback(true);
        transaction.SetFailureHandlingOptions(options);
        var result = action();
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException(failures.Errors.Count > 0
                ? string.Join(" ", failures.Errors)
                : "Revit did not commit the changes.");
        return result;
    }

    private sealed class Quiet : IFailuresPreprocessor
    {
        public List<string> Errors { get; } = new();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var rollBack = false;
            foreach (var failure in accessor.GetFailureMessages())
            {
                if (failure.GetSeverity() == FailureSeverity.Warning)
                    accessor.DeleteWarning(failure);
                else
                {
                    Errors.Add(failure.GetDescriptionText());
                    rollBack = true;
                }
            }
            return rollBack ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
