using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Controllers;

namespace NoteFusion.Tests.Auth;

public sealed class ControllerAuthorizationTests
{
    [Fact]
    public void No_controller_places_AllowAnonymous_at_class_level_above_an_Authorize_action()
    {
        var controllerTypes = typeof(PreviewController).Assembly
            .GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);

        foreach (var controller in controllerTypes)
        {
            var classAllowsAnonymous = controller.IsDefined(typeof(AllowAnonymousAttribute), inherit: true);
            if (!classAllowsAnonymous)
                continue;

            var overriddenActions = controller
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(m => m.IsDefined(typeof(AuthorizeAttribute), inherit: true))
                .Select(m => m.Name)
                .ToArray();

            Assert.True(
                overriddenActions.Length == 0,
                $"{controller.Name} has [AllowAnonymous] at class level overriding [Authorize] on: {string.Join(", ", overriddenActions)}");
        }
    }

    [Theory]
    [InlineData(typeof(PreviewController), nameof(PreviewController.Claim))]
    [InlineData(typeof(SupportController), nameof(SupportController.Intercom))]
    public void Authenticated_actions_inside_mixed_controllers_do_not_inherit_AllowAnonymous(Type controller, string actionName)
    {
        Assert.False(controller.IsDefined(typeof(AllowAnonymousAttribute), inherit: true));

        var method = controller.GetMethod(actionName, BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(method);
        Assert.True(method.IsDefined(typeof(AuthorizeAttribute), inherit: true));
        Assert.False(method.IsDefined(typeof(AllowAnonymousAttribute), inherit: true));
    }
}
