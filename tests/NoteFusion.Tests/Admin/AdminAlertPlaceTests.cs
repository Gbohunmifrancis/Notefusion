using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

public class AdminAlertPlaceTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Short_and_long_places_read_naturally()
    {
        var p = new GeoPlace("Ikeja", "Lagos", "Nigeria", "MTN NIGERIA");
        Assert.Equal("Ikeja, Nigeria", AdminAlertPlaces.Short(p));
        Assert.Equal("Ikeja, Lagos, Nigeria · MTN NIGERIA", AdminAlertPlaces.Long(p));
        Assert.Equal("Lagos, Nigeria", AdminAlertPlaces.Long(new GeoPlace("Lagos", "Lagos", "Nigeria", null)));
        Assert.Null(AdminAlertPlaces.Short(new GeoPlace(null, null, null, "X")));
    }

    [Fact]
    public async Task A_place_is_looked_up_once_an_hour_per_address()
    {
        var geo = new FixedGeoPlaceLookup();
        geo.Places["102.89.34.17"] = new GeoPlace("Ikeja", "Lagos", "Nigeria", null);
        var clock = new FixedClock(Now);
        var places = new AdminAlertPlaces(geo, new AdminPlaceCache(), clock);

        await places.ForAddressAsync("102.89.34.17", default);
        await places.ForAddressAsync("102.89.34.17", default);
        Assert.Equal(1, geo.Calls);
        clock.UtcNow = Now.AddMinutes(61);
        await places.ForAddressAsync("102.89.34.17", default);
        Assert.Equal(2, geo.Calls);
    }

    [Fact]
    public async Task A_miss_is_never_cached()
    {
        var geo = new FixedGeoPlaceLookup();
        var places = new AdminAlertPlaces(geo, new AdminPlaceCache(), new FixedClock(Now));
        await places.ForAddressAsync("203.0.113.9", default);
        await places.ForAddressAsync("203.0.113.9", default);
        Assert.Equal(2, geo.Calls);
    }

    [Fact]
    public void The_sign_in_push_names_the_place_and_device()
    {
        // The device is its own word, labelled so; on a lock screen it is clipped, never unlabelled.
        Assert.Equal("Francis signed in with the password from Ikeja, Nigeria, on a device that says it is Chro…",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "password", "web", "Ikeja, Nigeria", "Chrome 131 on Windows 11").Body);
        Assert.Equal("Francis signed in with the password on a device that says it is Chrome 131 on Windows 11.",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "password", "web", null, "Chrome 131 on Windows 11").Body);
        Assert.Equal("Francis signed in with the password from Ikeja, Nigeria. Not you? Change the password.",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "password", "web", "Ikeja, Nigeria").Body);
        Assert.Equal("Francis signed in on the web with the password. Not you? Change the password.",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "method=password", "web").Body);
        // The session's client is "app" or "web" (ClientKinds), and "Unknown device" is no device at all.
        Assert.Equal("Francis signed in on the phone app with the password. Not you? Change the password.",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "method=password", "app", null, "Unknown device").Body);
        Assert.Equal("Francis signed in with the password from Ikeja, Nigeria. Not you? Change the password.",
            AdminSecurityAlertCopy.SignIn("Francis Gbohunmi", "password", "app", "Ikeja, Nigeria", "Unknown device").Body);
    }
}
