using System.Globalization;
using Hardened.Requests.Abstract.Headers;
using VerificationGlue.Data;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Controllers;

/// <summary>
/// One row for each rule declared on a request model, each breaking that rule alone, and a
/// generated value that keeps every rule.
/// </summary>
/// <remarks>
/// <para>
/// The rows come from the rules VerificationGlue.Data reads off the model, so a constraint added
/// to a model gets a row here with no new test.
/// </para>
/// <para>
/// <c>ShipmentModel</c> has no pair. Its rules are in <c>ShipmentRules</c>, and the generator
/// reads a rules class only in the compilation that generates the plan, so its plan has no rule
/// to break and draws values the route refuses. <see cref="RulesClassValidationTests"/> covers
/// it by hand.
/// </para>
/// </remarks>
public class DeclaredRuleTests
{
    [VerifyTest, InvalidData]
    public async Task ARegistrationBreakingOneRuleIsRefused(
        InvalidCase<RegistrationModel> invalid,
        ITestWebApp testWebApp
    )
    {
        var response = await testWebApp.Post(invalid.Value, "/registration");

        response.StatusCode.Should().Be(400);
    }

    [VerifyTest]
    public async Task AGeneratedRegistrationIsAccepted(
        [Generate] RegistrationModel model,
        ITestWebApp testWebApp
    )
    {
        var response = await testWebApp.Post(model, "/registration");

        response.StatusCode.Should().Be(200);
    }

    [VerifyTest, InvalidData]
    public async Task AConsignmentBreakingOneRuleIsRefused(
        InvalidCase<ConsignmentModel> invalid,
        ITestWebApp testWebApp
    )
    {
        var consignment = invalid.Value;

        // The plan draws Shipment without ShipmentRules, so a shipment it sends breaks a rule the
        // row did not choose. An absent shipment is valid.
        consignment.Shipment = null;

        var response = await testWebApp.Post(consignment, "/registration/consignment");

        response.StatusCode.Should().Be(400);
    }

    [VerifyTest, InvalidData]
    public async Task AProfileBreakingOneRuleIsRefused(
        InvalidCase<ProfileForm> invalid,
        ITestWebApp testWebApp
    )
    {
        var response = await testWebApp.Post(AsFormBody(invalid.Value), "/form/profile", AsForm);

        response.StatusCode.Should().Be(400);
    }

    [VerifyTest]
    public async Task AGeneratedProfileIsAccepted(
        [Generate] ProfileForm profile,
        ITestWebApp testWebApp
    )
    {
        var response = await testWebApp.Post(AsFormBody(profile), "/form/profile", AsForm);

        response.StatusCode.Should().Be(200);
    }

    private static Action<TestWebRequest> AsForm =>
        request =>
            request.Headers[KnownHeaders.ContentType] = KnownContentType.FormUrlEncodedStringValues;

    private static string AsFormBody(ProfileForm profile)
    {
        var fields = new List<string>();

        Add("display_name", profile.DisplayName);
        Add("age", profile.Age.ToString(CultureInfo.InvariantCulture));
        Add("theme", profile.Theme);

        foreach (var interest in profile.Interests ?? [])
        {
            Add("interests", interest);
        }

        return string.Join("&", fields);

        void Add(string name, string? value)
        {
            if (value is not null)
            {
                fields.Add(name + "=" + Uri.EscapeDataString(value));
            }
        }
    }
}
