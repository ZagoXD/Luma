using System.Text.Json;
using Luma.Api.Data;
using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Luma.Tests;

public sealed class ImageLifecycleScenarios
{
    [Theory]
    [InlineData("consent")]
    [InlineData("underage")]
    [InlineData("deleted")]
    [InlineData("phone")]
    [InlineData("plan")]
    [InlineData("expired")]
    public async Task Lost_eligibility_before_generation_prevents_cost_and_delivery(string change)
    {
        await Run(change, duringGeneration: false);
    }

    [Theory]
    [InlineData("consent")]
    [InlineData("underage")]
    [InlineData("deleted")]
    [InlineData("phone")]
    [InlineData("plan")]
    [InlineData("expired")]
    public async Task Lost_eligibility_during_generation_prevents_delivery_and_removes_generated_media(string change)
    {
        await Run(change, duringGeneration: true);
    }

    private static async Task Run(string change, bool duringGeneration)
    {
        await using var db = new LumaDbContext(new DbContextOptionsBuilder<LumaDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const string phone = "+5511999991111";
        var user = new LumaUser { PhoneNumber = phone, ConsentAcceptedAt = DateTimeOffset.UtcNow,
            OnboardingStep = OnboardingSteps.Completed, IsAdultConfirmed = true };
        var account = new AccountUser { PhoneNumber = phone, Email = "image-lifecycle@example.invalid", Cpf = "52998224725" };
        var plan = new AccountSubscription { AccountUserId = account.Id, PhoneNumber = phone, PlanCode = "essencial",
            Status = SubscriptionStatuses.Active, CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddDays(10) };
        db.AddRange(user, account, plan); await db.SaveChangesAsync();
        async Task Change()
        {
            switch (change)
            {
                case "consent": user.ConsentAcceptedAt = null; break;
                case "underage": user.OnboardingStep = OnboardingSteps.UnderageBlocked; user.IsAdultConfirmed = false; break;
                case "deleted": account.DeletionRequestedAt = DateTimeOffset.UtcNow; break;
                case "phone": user.PhoneNumber = "+5511999992222"; account.PhoneNumber = user.PhoneNumber; break;
                case "plan": plan.PlanCode = "basico"; break;
                case "expired": plan.CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddMinutes(-1); break;
            }
            await db.SaveChangesAsync();
        }
        if (!duringGeneration) await Change();
        var generator = new Generation(duringGeneration ? Change : () => Task.CompletedTask);
        var deletion = new Deletion();
        using var services = new ServiceCollection().AddSingleton<UsageContext>().AddSingleton<IBabyImageService>(generator)
            .AddSingleton<IUserImageDeletion>(deletion).BuildServiceProvider();
        var work = new DurableWork { Kind = "image", Receipt = "SMlifecycle", ConversationKey = PrivacyRuntime.LookupHash(phone, "user.phone"),
            Payload = JsonSerializer.Serialize(new BabyImageJob(user.Id, phone, 8, DateTimeOffset.UtcNow)) };
        await BabyImageWorker.ProcessAsync(services, db, work, default);
        Assert.Empty(await db.DurableWork.Where(x => x.Kind == "outbound").ToListAsync());
        Assert.Equal(duringGeneration ? 1 : 0, generator.Calls);
        Assert.Equal(duringGeneration ? 1 : 0, deletion.Calls);
    }

    private sealed class Generation(Func<Task> beforeReturn) : IBabyImageService
    {
        public int Calls;
        public async Task<BabyImageResult> GenerateAsync(BabyDevelopmentInfo development, Guid userId, CancellationToken cancellationToken = default)
        { Calls++; await beforeReturn(); return new(true, "https://media.example.invalid/synthetic.png", "synthetic"); }
    }
    private sealed class Deletion : IUserImageDeletion
    {
        public int Calls;
        public Task DeleteAsync(Guid userId, CancellationToken ct) { Calls++; return Task.CompletedTask; }
    }
}
