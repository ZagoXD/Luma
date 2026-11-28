using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Luma.Tests;

public sealed class DurableImageTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Image_job_rechecks_entitlement_and_persists_media_or_failure_reply_without_sending(bool eligible, bool generated)
    {
        await using var db = new LumaDbContext(new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const string phone = "+5511999991111";
        var user = new LumaUser { PhoneNumber = phone, ConsentAcceptedAt = DateTimeOffset.UtcNow,
            OnboardingStep = OnboardingSteps.Completed, IsAdultConfirmed = true };
        var account = new AccountUser { PhoneNumber = phone, Email = "image@example.invalid", Cpf = "52998224725" };
        db.AddRange(user, account);
        db.AccountSubscriptions.Add(new() { AccountUserId = account.Id, PhoneNumber = phone, PlanCode = eligible ? "essencial" : "basico",
            Status = SubscriptionStatuses.Active, CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddDays(10) });
        await db.SaveChangesAsync();
        var fake = new Image(generated);
        using var services = new ServiceCollection().AddSingleton<IBabyImageService>(fake).AddSingleton<UsageContext>().BuildServiceProvider();
        var work = new DurableWork { Kind = "image", Receipt = "SMimage", ConversationKey = PrivacyRuntime.LookupHash(phone, "user.phone"),
            Payload = JsonSerializer.Serialize(new BabyImageJob(user.Id, phone, 8, DateTimeOffset.UtcNow)) };
        await BabyImageWorker.ProcessAsync(services, db, work, default);
        Assert.Equal(eligible ? 1 : 0, fake.Calls);
        var output = await db.DurableWork.Where(x => x.Kind == "outbound").SingleOrDefaultAsync();
        if (!eligible) { Assert.Null(output); return; }
        var message = JsonSerializer.Deserialize<OutgoingWork>(output!.Payload)!;
        Assert.Equal(account.Id, message.AccountId);
        Assert.Equal(generated ? "https://media.example.invalid/image.png" : null, message.MediaUrl);
        Assert.Contains(generated ? "educativa" : "Não consegui concluir", message.Body);
        Assert.Equal(work.Id, services.GetRequiredService<UsageContext>().OperationId);
    }

    private sealed class Image(bool available) : IBabyImageService
    {
        public int Calls { get; private set; }
        public Task<BabyImageResult> GenerateAsync(BabyDevelopmentInfo development, Guid userId, CancellationToken cancellationToken = default)
        { Calls++; return Task.FromResult(new BabyImageResult(available, available ? "https://media.example.invalid/image.png" : null, "Sintético")); }
    }
}
