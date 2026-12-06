using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using MimeKit;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.AccountProvisioning;

namespace TripMate.Infrastructure.UnitTests.Email;

public sealed class AccountProvisioningEmailDeliveryTests
{
    [Fact]
    public async Task ConfiguredGmail_DeliversTemporaryPasswordWithoutSmtpSettings()
    {
        const string recipient = "provider@example.test";
        const string temporaryPassword = "TestTemporaryPassword1!";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gmail:ClientId"] = "test-client",
            ["Gmail:ClientSecret"] = "test-secret",
            ["Gmail:RefreshToken"] = "test-refresh-token",
            ["Gmail:SenderEmail"] = "sender@example.test",
        }).Build();
        var transport = new RecordingGmailTransport();
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddInfrastructure(configuration);
        services.AddHttpClient<TripMate.Infrastructure.Email.GmailRestEmailSender>()
            .ConfigurePrimaryHttpMessageHandler(() => transport);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<IAccountProvisioningEmailSender>();

        var result = await sender.SendTemporaryPasswordAsync(recipient, temporaryPassword, CancellationToken.None);

        result.Should().Be(EmailDeliveryResult.Delivered);
        transport.Message.Should().NotBeNull();
        transport.Message!.To.Mailboxes.Should().ContainSingle().Which.Address.Should().Be(recipient);
        transport.Message.Subject.Should().Be("Tài khoản TripMate của bạn");
        transport.Message.TextBody.Should().Contain($"Mật khẩu tạm thời của bạn là {temporaryPassword}");
        transport.Message.TextBody.Should().Contain("Vui lòng đổi mật khẩu này ngay lần đăng nhập đầu tiên.");
    }

    private sealed class RecordingGmailTransport : HttpMessageHandler
    {
        public MimeMessage? Message { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.Host == "oauth2.googleapis.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { access_token = "test-access-token" }),
                };
            }

            request.RequestUri!.AbsoluteUri.Should().Be("https://gmail.googleapis.com/gmail/v1/users/me/messages/send");
            request.Headers.Authorization?.Parameter.Should().Be("test-access-token");
            var content = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            var raw = content.GetProperty("raw").GetString()!.Replace('-', '+').Replace('_', '/');
            using var stream = new MemoryStream(Convert.FromBase64String(raw.PadRight((raw.Length + 3) / 4 * 4, '=')));
            Message = await MimeMessage.LoadAsync(stream, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}