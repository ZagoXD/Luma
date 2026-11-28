using Luma.Api.Models;
using Luma.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Luma.Api.Fiscal;

namespace Luma.Api.Data;

public sealed class LumaDbContext(DbContextOptions<LumaDbContext> options) : DbContext(options)
{
    public DbSet<LumaUser> Users => Set<LumaUser>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();
    public DbSet<ConsentRecord> Consents => Set<ConsentRecord>();
    public DbSet<Cycle> Cycles => Set<Cycle>();
    public DbSet<CycleEvent> CycleEvents => Set<CycleEvent>();
    public DbSet<Pregnancy> Pregnancies => Set<Pregnancy>();
    public DbSet<PendingIntent> PendingIntents => Set<PendingIntent>();
    public DbSet<ConversationMessage> Messages => Set<ConversationMessage>();
    public DbSet<AccountUser> AccountUsers => Set<AccountUser>();
    public DbSet<AccountSession> AccountSessions => Set<AccountSession>();
    public DbSet<AuthRateLimit> AuthRateLimits => Set<AuthRateLimit>();
    public DbSet<AccountPhoneVerificationCode> AccountPhoneVerificationCodes => Set<AccountPhoneVerificationCode>();
    public DbSet<AccountSubscription> AccountSubscriptions => Set<AccountSubscription>();
    public DbSet<BillingPayment> BillingPayments => Set<BillingPayment>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<EmailLog> EmailLogs => Set<EmailLog>();
    public DbSet<SupportRequest> SupportRequests => Set<SupportRequest>();
    public DbSet<SupportRequestAttachmentMetadata> SupportRequestAttachmentMetadata => Set<SupportRequestAttachmentMetadata>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<BlockedConversation> BlockedConversations => Set<BlockedConversation>();
    public DbSet<AssistantTurnRecord> AssistantTurns => Set<AssistantTurnRecord>();
    public DbSet<UsageBucket> UsageBuckets => Set<UsageBucket>();
    public DbSet<UsageReceipt> UsageReceipts => Set<UsageReceipt>();
    public DbSet<UsageCall> UsageCalls => Set<UsageCall>();
    public DbSet<FiscalDocument> FiscalDocuments => Set<FiscalDocument>();
    public DbSet<StructuredRecordSession> StructuredRecordSessions => Set<StructuredRecordSession>();
    public DbSet<DurableWork> DurableWork => Set<DurableWork>();
    public DbSet<ConversationCheckpoint> ConversationCheckpoints => Set<ConversationCheckpoint>();
    public DbSet<AssistantToolExecution> AssistantToolExecutions => Set<AssistantToolExecution>();

    public override int SaveChanges()
    {
        ApplyPrivacyIndexes();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyPrivacyIndexes();
        return base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DurableWork>(e => {
            e.ToTable("durable_work"); e.HasKey(x => x.Id);
            e.Property(x => x.Position).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.Kind, x.Receipt }).IsUnique();
            e.HasIndex(x => new { x.Kind, x.State, x.AvailableAt });
            e.HasIndex(x => new { x.ConversationKey, x.CreatedAt });
            e.Property(x => x.Payload).HasConversion(ProtectedString("work.payload"));
            e.Property(x => x.LeaseToken).IsConcurrencyToken();
        });
        modelBuilder.Entity<ConversationCheckpoint>(e => {
            e.ToTable("conversation_checkpoints"); e.HasKey(x => x.UserId);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.PendingJson).HasConversion(ProtectedString("conversation.pending"));
            e.HasOne<LumaUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AssistantToolExecution>(e => {
            e.ToTable("assistant_tool_executions"); e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.Receipt, x.Sequence }).IsUnique();
            e.Property(x => x.OutcomeJson).HasConversion(ProtectedString("tool.outcome"));
            e.HasOne<LumaUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<UsageBucket>(e=>{e.ToTable("usage_buckets");e.HasKey(x=>x.Key);e.HasIndex(x=>x.AccountId);});
        modelBuilder.Entity<UsageReceipt>(e=>{e.ToTable("usage_receipts");e.HasKey(x=>x.Id);e.HasIndex(x=>new{x.AccountId,x.CreatedAt});});
        modelBuilder.Entity<UsageCall>(e=>{e.ToTable("usage_calls");e.HasKey(x=>x.Id);e.Property(x=>x.EstimatedUsd).HasPrecision(18,8);e.Property(x=>x.ReferenceCostUsd).HasPrecision(18,8);e.HasIndex(x=>new{x.AccountId,x.CreatedAt});});
        modelBuilder.Entity<FiscalDocument>(e=>{e.ToTable("fiscal_documents");e.HasKey(x=>x.Id);e.HasIndex(x=>x.PaymentId).IsUnique();e.Property(x=>x.Amount).HasPrecision(18,2);});
        modelBuilder.Entity<StructuredRecordSession>(e=>{e.ToTable("structured_record_sessions");e.HasKey(x=>x.UserId);e.Property(x=>x.State).HasConversion(ProtectedString("structured.session"));e.HasOne<LumaUser>().WithMany().HasForeignKey(x=>x.UserId).OnDelete(DeleteBehavior.Cascade);});
        modelBuilder.Entity<AuthRateLimit>(entity => {
            entity.ToTable("auth_rate_limits"); entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(128); entity.HasIndex(x => x.ExpiresAt);
        });
        modelBuilder.Entity<BillingPayment>(entity =>
        {
            entity.ToTable("billing_payments");
            entity.HasKey(payment => payment.Id);
            entity.Property(payment => payment.Id).HasMaxLength(160);
            entity.Property(payment => payment.Status).HasMaxLength(32);
            entity.Property(payment => payment.Amount).HasPrecision(18, 2);
            entity.Property(payment => payment.Currency).HasMaxLength(3);
            entity.HasOne<AccountSubscription>().WithMany().HasForeignKey(payment => payment.AccountSubscriptionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AssistantTurnRecord>(entity =>
        {
            entity.ToTable("assistant_turns");
            entity.HasKey(turn => turn.Id);
            entity.HasIndex(turn => new { turn.Provider, turn.MessageId }).IsUnique();
            entity.HasIndex(turn => new { turn.UserId, turn.CreatedAt });
            entity.Property(turn => turn.Request).HasConversion(ProtectedString("assistant.request"));
            entity.Property(turn => turn.Reply).HasConversion(ProtectedString("assistant.reply"));
            entity.HasOne<LumaUser>().WithMany().HasForeignKey(turn => turn.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        var accountEmailConverter = ProtectedString("account.email");
        var accountCpfConverter = ProtectedString("account.cpf");
        var accountNameConverter = ProtectedString("account.full_name");
        var accountPhoneConverter = ProtectedString("account.phone");
        var userPhoneConverter = ProtectedString("user.phone");
        var displayNameConverter = ProtectedNullableString("user.display_name");
        var contraceptiveConverter = ProtectedNullableString("user.preference.contraceptive_type");
        var metadataConverter = ProtectedString("cycle_event.metadata");
        var pendingPayloadConverter = ProtectedString("pending_intent.payload");
        var messageBodyConverter = ProtectedNullableString("conversation_message.body");
        var blockedFromConverter = ProtectedString("blocked_conversation.from");
        var blockedReasonConverter = ProtectedString("blocked_conversation.reason");
        var pregnancyReferenceConverter = ProtectedNullableString("pregnancy.start_reference");

        modelBuilder.Entity<LumaUser>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id);
            entity.HasIndex(user => user.PhoneHash).IsUnique();
            entity.Property(user => user.PhoneNumber).HasConversion(userPhoneConverter).HasMaxLength(1024).IsRequired();
            entity.Property(user => user.PhoneHash).HasMaxLength(128).IsRequired();
            entity.Property(user => user.DisplayName).HasConversion(displayNameConverter).HasMaxLength(1024);
            entity.Property(user => user.OnboardingStep).HasMaxLength(64).IsRequired();
            entity.Property(user => user.PendingAction).HasMaxLength(64);
            entity.HasOne(user => user.Preference)
                .WithOne(preference => preference.User)
                .HasForeignKey<UserPreference>(preference => preference.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserPreference>(entity =>
        {
            entity.ToTable("user_preferences");
            entity.HasKey(preference => preference.Id);
            entity.HasIndex(preference => preference.UserId).IsUnique();
            entity.Property(preference => preference.Language).HasMaxLength(16).IsRequired();
            entity.Property(preference => preference.ContraceptiveType).HasConversion(contraceptiveConverter).HasMaxLength(1024);
        });

        modelBuilder.Entity<ConsentRecord>(entity =>
        {
            entity.ToTable("consents");
            entity.HasKey(consent => consent.Id);
            entity.HasIndex(consent => new { consent.UserId, consent.ConsentType });
            entity.Property(consent => consent.ConsentType).HasMaxLength(80).IsRequired();
            entity.Property(consent => consent.Version).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<Cycle>(entity =>
        {
            entity.ToTable("cycles");
            entity.HasKey(cycle => cycle.Id);
            entity.HasIndex(cycle => new { cycle.UserId, cycle.StartDate });
            entity.Property(cycle => cycle.Status).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<CycleEvent>(entity =>
        {
            entity.ToTable("cycle_events");
            entity.HasKey(ev => ev.Id);
            entity.HasIndex(ev => new { ev.UserId, ev.Date, ev.Type });
            entity.Property(ev => ev.Type).HasMaxLength(64).IsRequired();
            entity.Property(ev => ev.Source).HasMaxLength(32).IsRequired();
            entity.Property(ev => ev.MetadataJson).HasConversion(metadataConverter).HasColumnType("jsonb").IsRequired();
        });

        modelBuilder.Entity<Pregnancy>(entity =>
        {
            entity.ToTable("pregnancies");
            entity.HasKey(pregnancy => pregnancy.Id);
            entity.HasIndex(pregnancy => new { pregnancy.UserId, pregnancy.Status });
            entity.Property(pregnancy => pregnancy.Status).HasMaxLength(32).IsRequired();
            entity.Property(pregnancy => pregnancy.StartReference).HasConversion(pregnancyReferenceConverter).HasMaxLength(1024);
        });

        modelBuilder.Entity<PendingIntent>(entity =>
        {
            entity.ToTable("pending_intents");
            entity.HasKey(intent => intent.Id);
            entity.HasIndex(intent => new { intent.UserId, intent.Status, intent.CreatedAt });
            entity.Property(intent => intent.Intent).HasMaxLength(64).IsRequired();
            entity.Property(intent => intent.RequiredBeforeAction).HasMaxLength(64).IsRequired();
            entity.Property(intent => intent.Status).HasMaxLength(32).IsRequired();
            entity.Property(intent => intent.PayloadJson).HasConversion(pendingPayloadConverter).HasColumnType("jsonb").IsRequired();
        });

        modelBuilder.Entity<ConversationMessage>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(message => message.Id);
            entity.HasIndex(message => new { message.UserId, message.CreatedAt });
            entity.Property(message => message.Direction).HasMaxLength(16).IsRequired();
            entity.Property(message => message.Provider).HasMaxLength(32).IsRequired();
            entity.Property(message => message.ProviderMessageId).HasMaxLength(128);
            entity.Property(message => message.Body).HasConversion(messageBodyConverter).HasMaxLength(8192);
        });

        modelBuilder.Entity<AccountUser>(entity =>
        {
            entity.ToTable("account_users");
            entity.HasKey(user => user.Id);
            entity.HasIndex(user => user.EmailHash).IsUnique();
            entity.HasIndex(user => user.CpfHash).IsUnique();
            entity.HasIndex(user => user.PhoneHash).IsUnique();
            entity.Property(user => user.Email).HasConversion(accountEmailConverter).HasMaxLength(1024).IsRequired();
            entity.Property(user => user.EmailHash).HasMaxLength(128).IsRequired();
            entity.Property(user => user.Cpf).HasConversion(accountCpfConverter).HasMaxLength(1024).IsRequired();
            entity.Property(user => user.CpfHash).HasMaxLength(128).IsRequired();
            entity.Property(user => user.FullName).HasConversion(accountNameConverter).HasMaxLength(1024).IsRequired();
            entity.Property(user => user.PasswordHash).HasMaxLength(512).IsRequired();
            entity.Property(user => user.PhoneNumber).HasConversion(accountPhoneConverter).HasMaxLength(1024).IsRequired();
            entity.Property(user => user.PhoneHash).HasMaxLength(128).IsRequired();
            entity.Property(user => user.BillingCustomerId).HasMaxLength(128);
        });

        modelBuilder.Entity<AccountSession>(entity =>
        {
            entity.ToTable("account_sessions");
            entity.HasKey(session => session.Id);
            entity.HasIndex(session => session.TokenHash).IsUnique();
            entity.HasIndex(session => new { session.AccountUserId, session.ExpiresAt });
            entity.Property(session => session.TokenHash).HasMaxLength(128).IsRequired();
            entity.HasOne(session => session.AccountUser)
                .WithMany(user => user.Sessions)
                .HasForeignKey(session => session.AccountUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AccountPhoneVerificationCode>(entity =>
        {
            entity.ToTable("account_phone_verification_codes");
            entity.HasKey(code => code.Id);
            entity.HasIndex(code => new { code.AccountUserId, code.PhoneHash, code.Purpose, code.ExpiresAt });
            entity.Property(code => code.PhoneNumber).HasConversion(accountPhoneConverter).HasMaxLength(1024).IsRequired();
            entity.Property(code => code.PhoneHash).HasMaxLength(128).IsRequired();
            entity.Property(code => code.Purpose).HasMaxLength(32).IsRequired();
            entity.Property(code => code.CodeHash).HasMaxLength(128).IsRequired();
            entity.HasOne(code => code.AccountUser)
                .WithMany(user => user.PhoneVerificationCodes)
                .HasForeignKey(code => code.AccountUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AccountSubscription>(entity =>
        {
            entity.ToTable("account_subscriptions");
            entity.HasKey(subscription => subscription.Id);
            entity.HasIndex(subscription => new { subscription.PhoneHash, subscription.Status, subscription.CurrentPeriodEndsAt });
            entity.Property(subscription => subscription.PhoneNumber).HasConversion(accountPhoneConverter).HasMaxLength(1024).IsRequired();
            entity.Property(subscription => subscription.PhoneHash).HasMaxLength(128).IsRequired();
            entity.Property(subscription => subscription.PlanCode).HasMaxLength(32).IsRequired();
            entity.Property(subscription => subscription.BillingInterval).HasMaxLength(32).IsRequired();
            entity.Property(subscription => subscription.Status).HasMaxLength(32).IsRequired();
            entity.Property(subscription => subscription.BillingProvider).HasMaxLength(32);
            entity.Property(subscription => subscription.ProviderSubscriptionId).HasMaxLength(128);
            entity.Property(subscription => subscription.ProviderPlanId).HasMaxLength(128);
            entity.Property(subscription => subscription.PaymentMethod).HasMaxLength(16);
            entity.Property(subscription => subscription.PendingPlanCode).HasMaxLength(32);
            entity.Property(subscription => subscription.PendingBillingInterval).HasMaxLength(32);
            entity.HasOne(subscription => subscription.AccountUser)
                .WithMany(user => user.Subscriptions)
                .HasForeignKey(subscription => subscription.AccountUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetToken>(entity =>
        {
            entity.ToTable("password_reset_tokens");
            entity.HasKey(token => token.Id);
            entity.HasIndex(token => token.TokenHash).IsUnique();
            entity.HasIndex(token => new { token.AccountUserId, token.ExpiresAt });
            entity.Property(token => token.TokenHash).HasMaxLength(128).IsRequired();
            entity.Property(token => token.RequestIp).HasMaxLength(128);
            entity.Property(token => token.UserAgent).HasMaxLength(512);
            entity.HasOne(token => token.AccountUser)
                .WithMany(user => user.PasswordResetTokens)
                .HasForeignKey(token => token.AccountUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailLog>(entity =>
        {
            entity.ToTable("email_logs");
            entity.HasKey(log => log.Id);
            entity.HasIndex(log => new { log.To, log.CreatedAt });
            entity.Property(log => log.To).HasMaxLength(320).IsRequired();
            entity.Property(log => log.TemplateId).HasMaxLength(128).IsRequired();
            entity.Property(log => log.Provider).HasMaxLength(32).IsRequired();
            entity.Property(log => log.ProviderMessageId).HasMaxLength(128);
            entity.Property(log => log.Status).HasMaxLength(32).IsRequired();
            entity.Property(log => log.Error).HasMaxLength(512);
        });

        modelBuilder.Entity<SupportRequest>(entity =>
        {
            entity.ToTable("support_requests");
            entity.HasKey(request => request.Id);
            entity.HasIndex(request => new { request.UserId, request.CreatedAt });
            entity.Property(request => request.UserName).HasMaxLength(1024).IsRequired();
            entity.Property(request => request.UserEmail).HasMaxLength(1024).IsRequired();
            entity.Property(request => request.Subject).HasMaxLength(200).IsRequired();
            entity.Property(request => request.Description).HasMaxLength(5000).IsRequired();
            entity.Property(request => request.Status).HasMaxLength(32).IsRequired();
            entity.HasOne(request => request.User)
                .WithMany()
                .HasForeignKey(request => request.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SupportRequestAttachmentMetadata>(entity =>
        {
            entity.ToTable("support_request_attachment_metadata");
            entity.HasKey(attachment => attachment.Id);
            entity.HasIndex(attachment => attachment.SupportRequestId);
            entity.Property(attachment => attachment.FileName).HasMaxLength(255).IsRequired();
            entity.Property(attachment => attachment.ContentType).HasMaxLength(128).IsRequired();
            entity.HasOne(attachment => attachment.SupportRequest)
                .WithMany(request => request.Attachments)
                .HasForeignKey(attachment => attachment.SupportRequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationPreference>(entity =>
        {
            entity.ToTable("notification_preferences");
            entity.HasKey(preference => preference.Id);
            entity.HasIndex(preference => preference.UserId).IsUnique();
            entity.Property(preference => preference.TimeZone).HasMaxLength(64).IsRequired();
            entity.HasOne(preference => preference.User)
                .WithMany()
                .HasForeignKey(preference => preference.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationDelivery>(entity =>
        {
            entity.ToTable("notification_deliveries");
            entity.HasKey(delivery => delivery.Id);
            entity.HasIndex(delivery => new { delivery.UserId, delivery.Type, delivery.ScheduledForDate }).IsUnique();
            entity.Property(delivery => delivery.Type).HasMaxLength(64).IsRequired();
            entity.Property(delivery => delivery.Status).HasMaxLength(32).IsRequired();
            entity.Property(delivery => delivery.Provider).HasMaxLength(32);
            entity.Property(delivery => delivery.ProviderMessageId).HasMaxLength(128);
            entity.Property(delivery => delivery.ErrorMessage).HasMaxLength(512);
            entity.HasOne(delivery => delivery.User)
                .WithMany()
                .HasForeignKey(delivery => delivery.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BlockedConversation>(entity =>
        {
            entity.ToTable("blocked_conversations");
            entity.HasKey(blocked => blocked.Id);
            entity.HasIndex(blocked => new { blocked.Provider, blocked.CreatedAt });
            entity.Property(blocked => blocked.Provider).HasMaxLength(32).IsRequired();
            entity.Property(blocked => blocked.From).HasConversion(blockedFromConverter).HasMaxLength(1024).IsRequired();
            entity.Property(blocked => blocked.FromHash).HasMaxLength(128).IsRequired();
            entity.Property(blocked => blocked.Reason).HasConversion(blockedReasonConverter).HasMaxLength(1024).IsRequired();
        });
    }

    private void ApplyPrivacyIndexes()
    {
        foreach (var entry in ChangeTracker.Entries<AccountUser>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.EmailHash = PrivacyRuntime.LookupHash(entry.Entity.Email, "account.email");
                entry.Entity.CpfHash = PrivacyRuntime.LookupHash(entry.Entity.Cpf, "account.cpf");
                entry.Entity.PhoneHash = PrivacyRuntime.LookupHash(entry.Entity.PhoneNumber, "account.phone");
            }
        }

        foreach (var entry in ChangeTracker.Entries<LumaUser>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.PhoneHash = PrivacyRuntime.LookupHash(entry.Entity.PhoneNumber, "user.phone");
            }
        }

        foreach (var entry in ChangeTracker.Entries<AccountSubscription>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.PhoneHash = PrivacyRuntime.LookupHash(entry.Entity.PhoneNumber, "account.phone");
            }
        }

        foreach (var entry in ChangeTracker.Entries<AccountPhoneVerificationCode>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.PhoneHash = PrivacyRuntime.LookupHash(entry.Entity.PhoneNumber, "account.phone");
            }
        }

        foreach (var entry in ChangeTracker.Entries<BlockedConversation>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.FromHash = PrivacyRuntime.LookupHash(entry.Entity.From, "blocked_conversation.from");
            }
        }
    }

    private static ValueConverter<string, string> ProtectedString(string purpose)
    {
        return new ValueConverter<string, string>(
            value => PrivacyRuntime.Protect(value, purpose),
            value => PrivacyRuntime.Unprotect(value, purpose));
    }

    private static ValueConverter<string?, string?> ProtectedNullableString(string purpose)
    {
        return new ValueConverter<string?, string?>(
            value => string.IsNullOrEmpty(value) ? value : PrivacyRuntime.Protect(value, purpose),
            value => string.IsNullOrEmpty(value) ? value : PrivacyRuntime.Unprotect(value, purpose));
    }
}
