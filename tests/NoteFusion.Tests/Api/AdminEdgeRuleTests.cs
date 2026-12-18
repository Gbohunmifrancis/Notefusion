using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using NoteFusion.Api.Auth;
using NoteFusion.Tests.Practice;

namespace NoteFusion.Tests.Api;

public class AdminEdgeRuleTests
{
    [Fact]
    public void The_edge_rule_lets_a_bearer_token_through_and_exempts_exactly_the_locked_phone_routes()
    {
        var expression = AdminEdgeRule.Expression();
        Assert.Contains("starts_with(http.request.headers[\"authorization\"][*], \"Bearer eyJ\")", expression);
        Assert.Contains("lower(http.request.uri.path)", expression);
        Assert.Contains("method ne \"OPTIONS\"", expression);

        var open = new List<string>();
        var shut = new List<string>();
        foreach (var type in typeof(AdminEdgeRule).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            // A class's own [Route] replaces the one it inherits, as MVC reads them.
            var own = type.GetCustomAttributes<RouteAttribute>(false).ToList();
            var classRoutes = (own.Count > 0 ? own : type.GetCustomAttributes<RouteAttribute>(true).ToList()).Select(r => r.Template).ToList();
            var classOpen = type.GetCustomAttribute<AllowLockedPhoneAttribute>(true) is not null;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var verbs = method.GetCustomAttributes<HttpMethodAttribute>(true).ToList();
                if (verbs.Count == 0) continue;
                var allowed = classOpen || method.GetCustomAttribute<AllowLockedPhoneAttribute>() is not null;
                foreach (var verb in verbs)
                {
                    var routes = new List<string>();
                    var action = verb.Template ?? string.Empty;
                    if (action.StartsWith('/') || action.StartsWith("~/")) routes.Add(action);
                    else routes.AddRange(classRoutes.Select(c => action.Length == 0 ? c : $"{c.TrimEnd('/')}/{action}"));
                    foreach (var route in routes)
                    {
                        var path = "/" + route.TrimStart('~').TrimStart('/')
                            .Replace("[controller]", type.Name.Replace("Controller", string.Empty), StringComparison.OrdinalIgnoreCase);
                        path = path.ToLowerInvariant();
                        if (!path.StartsWith("/api/admin")) continue;
                        (allowed ? open : shut).Add(path);
                    }
                }
            }
        }

        Assert.NotEmpty(open);
        Assert.NotEmpty(shut);
        foreach (var path in open)
            Assert.True(Exempt(path), $"{path} works while locked but the edge rule would block it");
        foreach (var path in shut)
            Assert.False(Exempt(path), $"{path} wants a pass but the edge rule exempts it");
        // An exempt entry must be a real route, so a stale one fails here.
        foreach (var exempt in AdminEdgeRule.ExemptPaths)
            Assert.Contains(exempt, open);
        foreach (var prefix in AdminEdgeRule.ExemptPrefixes)
            Assert.Contains(open, p => p.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public void The_cloudflare_doc_holds_the_rule_as_written()
    {
        var doc = File.ReadAllText(Path.Combine(CarolPathTests.RepoRoot(), "ops", "cloudflare", "api-admin-waf.md"))
            .Replace("\r\n", "\n");
        Assert.Contains(AdminEdgeRule.Expression(), doc);
    }

    private static bool Exempt(string path)
        => AdminEdgeRule.ExemptPaths.Contains(path)
           || AdminEdgeRule.ExemptPrefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal));
}
