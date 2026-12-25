using System.Text;
using Npgsql;

namespace Backend.Errors;

/// <summary>
/// recognizes failures caused by text the database cannot store
/// </summary>
public static class UnstorableText {

    /// <summary>
    /// describes why the text behind a failure cannot be stored
    /// </summary>
    /// <param name="exception">failure to examine including its inner exceptions</param>
    /// <returns>description fit for the caller, null when the failure has another cause</returns>
    public static string Describe(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException) {
            switch (current) {
                case PostgresException { SqlState: PostgresErrorCodes.CharacterNotInRepertoire } rejection when rejection.MessageText.EndsWith("0x00"):
                    return "Text contains a NUL character (U+0000), which cannot be stored.";
                case PostgresException {
                    SqlState: PostgresErrorCodes.ProgramLimitExceeded,
                    Routine: "_bt_check_third_page" or "index_form_tuple_context" or "index_form_tuple"
                }:
                    return "Text is too long to be stored.";
                case EncoderFallbackException:
                    return "Text contains an unpaired surrogate, which cannot be stored.";
            }
        }

        return null;
    }
}
