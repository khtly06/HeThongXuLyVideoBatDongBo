namespace MediaApi.Endpoints;

internal static class ApiErrors
{
    public static IResult Problem(int statusCode, string code, string title, string detail) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}
