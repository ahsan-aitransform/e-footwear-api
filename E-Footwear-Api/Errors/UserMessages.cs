namespace E_Footwear_Api.Errors;

/// <summary>
/// The sentences a person reads when something fails for a reason the business code did not word itself. They say what happened and what to do next,
/// and never name a table, a constraint or a class. The frontend translates them by their error code (lib/api/normaliseApiProblem.ts).
/// </summary>
public static class UserMessages
{
    public const string ServerFault = "Something went wrong on our side. Please try again. If it happens again, share the reference number with support.";
    public const string DatabaseUnavailable = "The system cannot reach the database right now. Wait a moment and try again.";
    public const string DatabaseOutOfDate = "This part of the system is not ready yet because the database needs an update. Contact your administrator.";
    public const string ConcurrentUpdate = "The record was changed by someone else. Reload it and try again.";
    public const string BusyTryAgain = "Someone else was changing the same data at that moment. Please try again.";
    public const string AlreadyExists = "This already exists. Use a different name, code or number.";
    public const string RecordLinked = "This cannot be done because the record is used elsewhere, or something it needs no longer exists.";
    public const string ValueNotAllowed = "Some of the values are not allowed. Check what you entered and try again.";
    public const string NotAllowed = "You are not allowed to do this. Ask the company owner if you need access.";
    public const string UnreadableRequest = "The request could not be read. Check the file size and the values, then try again.";
    public const string TooManyRequests = "Too many attempts. Wait a minute and try again.";
    public const string AddressNotFound = "What you asked for was not found.";
    public const string ValueNotValid = "This value is not valid.";
    public const string ValueRequired = "This field is required.";
    public const string AskAiNotConfigured = "Ask AI is not set up on this server yet. The administrator must add the AI key and the read-only database login.";
    public const string AskAiHourlyLimitReached = "You have asked the most questions allowed in one hour. Try again later.";
}
