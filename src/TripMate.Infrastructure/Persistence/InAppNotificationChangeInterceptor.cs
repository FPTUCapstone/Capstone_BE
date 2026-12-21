using System.Data.Common;
using System.Runtime.CompilerServices;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Infrastructure.Persistence;

/// <summary>
/// Automatically notifies connected SignalR clients whenever an InApp notification
/// is created, deleted, or changes read/delivery status, and enqueues mobile push
/// delivery for newly created service booking notifications, strictly after the
/// database write (or enclosing transaction) commits.
/// </summary>
public sealed class InAppNotificationChangeInterceptor(
    IInAppNotificationNotifier? notifier,
    Action<long>? enqueueServicePush = null)
    : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly ConditionalWeakTable<DbContext, PendingState> _states = new();

    public InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        CaptureAffectedNotifications(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        CaptureAffectedNotifications(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        var (userIds, serviceIds) = ResolveSaved(eventData.Context);
        if (userIds is { Count: > 0 })
        {
            NotifyUsersAsync(userIds).GetAwaiter().GetResult();
        }

        if (serviceIds is { Count: > 0 })
        {
            EnqueueServicePushes(serviceIds);
        }

        return result;
    }

    public async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        var (userIds, serviceIds) = ResolveSaved(eventData.Context);
        if (userIds is { Count: > 0 })
        {
            await NotifyUsersAsync(userIds);
        }

        if (serviceIds is { Count: > 0 })
        {
            EnqueueServicePushes(serviceIds);
        }

        return result;
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) =>
        ClearCurrentSave(eventData.Context);

    public Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ClearCurrentSave(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionCommitted(
        DbTransaction transaction,
        TransactionEndEventData eventData)
    {
        var (userIds, serviceIds) = DrainCommittedTransaction(eventData.Context, eventData.TransactionId);
        if (userIds is { Count: > 0 })
        {
            NotifyUsersAsync(userIds).GetAwaiter().GetResult();
        }

        if (serviceIds is { Count: > 0 })
        {
            EnqueueServicePushes(serviceIds);
        }
    }

    public async Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        var (userIds, serviceIds) = DrainCommittedTransaction(eventData.Context, eventData.TransactionId);
        if (userIds is { Count: > 0 })
        {
            await NotifyUsersAsync(userIds);
        }

        if (serviceIds is { Count: > 0 })
        {
            EnqueueServicePushes(serviceIds);
        }
    }

    public void TransactionRolledBack(
        DbTransaction transaction,
        TransactionEndEventData eventData) =>
        ClearTransactionState(eventData.Context, eventData.TransactionId);

    public Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ClearTransactionState(eventData.Context, eventData.TransactionId);
        return Task.CompletedTask;
    }

    public void TransactionFailed(
        DbTransaction transaction,
        TransactionErrorEventData eventData) =>
        ClearTransactionState(eventData.Context, eventData.TransactionId);

    public Task TransactionFailedAsync(
        DbTransaction transaction,
        TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ClearTransactionState(eventData.Context, eventData.TransactionId);
        return Task.CompletedTask;
    }

    private void CaptureAffectedNotifications(DbContext? context)
    {
        if ((notifier is null && enqueueServicePush is null) || context is null)
        {
            return;
        }

        var state = _states.GetOrCreateValue(context);
        state.CurrentSaveNotifications.Clear();
        state.CurrentSaveAddedServiceNotifications.Clear();

        foreach (var entry in context.ChangeTracker.Entries<Notification>())
        {
            if (entry.Entity.Channel != NotificationChannel.InApp)
            {
                continue;
            }

            if (notifier is not null
                && (entry.State is EntityState.Added or EntityState.Deleted
                    || (entry.State == EntityState.Modified
                        && entry.Property(notification => notification.Status).IsModified)))
            {
                state.CurrentSaveNotifications.Add(entry.Entity);
            }

            if (enqueueServicePush is not null
                && entry.State == EntityState.Added
                && IsServicePushCandidate(entry.Entity))
            {
                state.CurrentSaveAddedServiceNotifications.Add(entry.Entity);
            }
        }
    }

    private (HashSet<long>? UserIds, HashSet<long>? ServiceNotificationIds) ResolveSaved(DbContext? context)
    {
        if ((notifier is null && enqueueServicePush is null)
            || context is null
            || !_states.TryGetValue(context, out var state))
        {
            return (null, null);
        }

        var currentTx = context.Database.CurrentTransaction;
        var savedUserIds = ExtractUserIds(state.CurrentSaveNotifications);
        var savedServiceIds = ExtractNotificationIds(state.CurrentSaveAddedServiceNotifications);
        state.CurrentSaveNotifications.Clear();
        state.CurrentSaveAddedServiceNotifications.Clear();

        if (currentTx is not null)
        {
            StageForTransaction(state, currentTx.TransactionId, savedUserIds, savedServiceIds);
            return (null, null);
        }

        // Any previously staged transaction state without a commit belonged to an abandoned
        // transaction that was disposed without committing.
        state.ClearTransaction();
        return (
            savedUserIds.Count > 0 ? savedUserIds : null,
            savedServiceIds.Count > 0 ? savedServiceIds : null);
    }

    internal void StageForTransactionForTesting(
        DbContext context,
        Guid transactionId,
        IEnumerable<long> userIds,
        IEnumerable<long>? serviceNotificationIds = null)
    {
        var state = _states.GetOrCreateValue(context);
        StageForTransaction(state, transactionId, userIds, serviceNotificationIds ?? []);
    }

    internal async Task FlushTransactionForTestingAsync(DbContext context, Guid transactionId)
    {
        var (userIds, serviceIds) = DrainCommittedTransaction(context, transactionId);
        if (userIds is { Count: > 0 })
        {
            await NotifyUsersAsync(userIds);
        }

        if (serviceIds is { Count: > 0 })
        {
            EnqueueServicePushes(serviceIds);
        }
    }

    internal void ClearTransactionForTesting(DbContext context, Guid transactionId) =>
        ClearTransactionState(context, transactionId);

    private static void StageForTransaction(
        PendingState state,
        Guid transactionId,
        IEnumerable<long> userIds,
        IEnumerable<long> serviceNotificationIds)
    {
        if (state.PendingTransactionId != transactionId)
        {
            state.TransactionPendingUserIds.Clear();
            state.TransactionPendingServiceNotificationIds.Clear();
            state.PendingTransactionId = transactionId;
        }

        foreach (var userId in userIds)
        {
            if (userId > 0)
            {
                state.TransactionPendingUserIds.Add(userId);
            }
        }

        foreach (var notificationId in serviceNotificationIds)
        {
            if (notificationId > 0)
            {
                state.TransactionPendingServiceNotificationIds.Add(notificationId);
            }
        }
    }

    private (HashSet<long>? UserIds, HashSet<long>? ServiceNotificationIds) DrainCommittedTransaction(
        DbContext? context,
        Guid transactionId)
    {
        if ((notifier is null && enqueueServicePush is null)
            || context is null
            || !_states.TryGetValue(context, out var state))
        {
            return (null, null);
        }

        if (state.PendingTransactionId != transactionId)
        {
            return (null, null);
        }

        var userIds = state.TransactionPendingUserIds.Count > 0
            ? new HashSet<long>(state.TransactionPendingUserIds)
            : null;
        var serviceIds = state.TransactionPendingServiceNotificationIds.Count > 0
            ? new HashSet<long>(state.TransactionPendingServiceNotificationIds)
            : null;
        state.ClearTransaction();
        return (userIds, serviceIds);
    }

    private void ClearCurrentSave(DbContext? context)
    {
        if (context is not null && _states.TryGetValue(context, out var state))
        {
            state.CurrentSaveNotifications.Clear();
            state.CurrentSaveAddedServiceNotifications.Clear();
        }
    }

    private void ClearTransactionState(DbContext? context, Guid transactionId)
    {
        if (context is not null
            && _states.TryGetValue(context, out var state)
            && state.PendingTransactionId == transactionId)
        {
            state.ClearTransaction();
        }
    }

    private static bool IsServicePushCandidate(Notification notification) =>
        notification.Channel == NotificationChannel.InApp
        && string.Equals(notification.RelatedEntityType, ProviderRequestEvents.EntityType, StringComparison.Ordinal)
        && notification.RelatedEntityId is > 0;

    private static HashSet<long> ExtractUserIds(List<Notification> notifications)
    {
        var userIds = new HashSet<long>();
        foreach (var notification in notifications)
        {
            var userId = notification.UserId > 0
                ? notification.UserId
                : notification.User?.Id ?? 0;
            if (userId > 0)
            {
                userIds.Add(userId);
            }
        }

        return userIds;
    }

    private static HashSet<long> ExtractNotificationIds(List<Notification> notifications)
    {
        var ids = new HashSet<long>();
        foreach (var notification in notifications)
        {
            if (notification.Id > 0)
            {
                ids.Add(notification.Id);
            }
        }

        return ids;
    }

    private async Task NotifyUsersAsync(HashSet<long> userIds)
    {
        if (notifier is null)
        {
            return;
        }

        foreach (var userId in userIds)
        {
            try
            {
                // Post-commit best-effort hint: never fail a committed database write
                // if the realtime transport throws or the sender disconnects.
                await notifier.NotifyInboxChangedAsync(userId, CancellationToken.None);
            }
            catch
            {
                // SignalRInAppNotificationNotifier already logs transport warnings.
            }
        }
    }

    private void EnqueueServicePushes(HashSet<long> notificationIds)
    {
        if (enqueueServicePush is null)
        {
            return;
        }

        foreach (var notificationId in notificationIds)
        {
            try
            {
                enqueueServicePush(notificationId);
            }
            catch
            {
                // Post-commit best-effort push enqueue must never fail a committed write.
            }
        }
    }

    private sealed class PendingState
    {
        public List<Notification> CurrentSaveNotifications { get; } = [];
        public List<Notification> CurrentSaveAddedServiceNotifications { get; } = [];
        public Guid? PendingTransactionId { get; set; }
        public HashSet<long> TransactionPendingUserIds { get; } = [];
        public HashSet<long> TransactionPendingServiceNotificationIds { get; } = [];

        public void ClearTransaction()
        {
            PendingTransactionId = null;
            TransactionPendingUserIds.Clear();
            TransactionPendingServiceNotificationIds.Clear();
        }
    }
}