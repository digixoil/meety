using Meety.Server.Api;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Identity;

public sealed record IdentityResponse(string? DisplayName);

public sealed record UpdateIdentityRequest(string? DisplayName);

public static class IdentityEndpoints
{
    public static RouteGroupBuilder MapIdentityEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder group = api.MapGroup("/identity").WithTags("Identity");

        group.MapGet("/", (HttpContext context, VisitorIdentity identity) =>
            TypedResults.Ok(new IdentityResponse(identity.GetDisplayName(context))));

        group.MapPut("/", Results<Ok<IdentityResponse>, ProblemHttpResult> (UpdateIdentityRequest request, HttpContext context, VisitorIdentity identity) =>
        {
            if (!DisplayName.TryNormalize(request.DisplayName, out string name, out string error))
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid display name", detail: error);
            }

            identity.SetDisplayName(context, name);
            return TypedResults.Ok(new IdentityResponse(name));
        }).RequireRateLimiting(RateLimitPolicies.Identity);

        group.MapDelete("/", (HttpContext context, VisitorIdentity identity) =>
        {
            identity.Clear(context);
            return TypedResults.NoContent();
        }).RequireRateLimiting(RateLimitPolicies.Identity);

        return api;
    }
}
