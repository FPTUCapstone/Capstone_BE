using System.Threading.Channels;

using TripMate.Application.Features.Traveler.Invoices.Common;

namespace TripMate.Infrastructure.Email;

internal sealed class BookingInvoiceEmailQueue : IBookingInvoiceEmailQueue
{
    internal const int Capacity = 128;

    private readonly Channel<BookingInvoiceEmailDispatch> _channel =
        Channel.CreateBounded<BookingInvoiceEmailDispatch>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false,
        });

    public bool TryEnqueue(BookingInvoiceEmailDispatch dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        return _channel.Writer.TryWrite(dispatch);
    }

    internal IAsyncEnumerable<BookingInvoiceEmailDispatch> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
