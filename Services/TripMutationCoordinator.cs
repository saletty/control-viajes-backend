using System.Data;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Control_de_viajes.Services;

public sealed class TripMutationCoordinator
{
    private readonly AppDbContext _context;

    public TripMutationCoordinator(AppDbContext context)
    {
        _context = context;
    }

    public async Task<LockedTripMutation?> LockTripAsync(int tripId, CancellationToken cancellationToken = default)
    {
        var transaction = await _context.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);

        try
        {
            var trip = await _context.Trips
                .FromSqlInterpolated($"SELECT * FROM \"Trips\" WHERE \"Id\" = {tripId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);

            if (trip is null)
            {
                await transaction.DisposeAsync();
                return null;
            }

            return new LockedTripMutation(trip, transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}

public sealed class LockedTripMutation : IAsyncDisposable
{
    private readonly IDbContextTransaction _transaction;
    private bool _completed;
    private bool _disposed;

    internal LockedTripMutation(Trip trip, IDbContextTransaction transaction)
    {
        Trip = trip;
        _transaction = transaction;
    }

    public Trip Trip { get; }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await _transaction.CommitAsync(cancellationToken);
        _completed = true;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_completed)
        {
            return;
        }

        await _transaction.RollbackAsync(cancellationToken);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!_completed)
        {
            await RollbackAsync();
        }

        await _transaction.DisposeAsync();
        _disposed = true;
    }
}
