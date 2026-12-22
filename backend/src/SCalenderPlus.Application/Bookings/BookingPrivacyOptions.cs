using System.ComponentModel.DataAnnotations;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Application.Bookings;

/// <summary>How long data of booking guests is kept (<c>Booking__*</c>), read by api and worker.</summary>
public sealed class BookingPrivacyOptions
{
    public const string SectionName = "Booking";

    /// <summary>Default of new pages: days after the appointment until name, email and answers are deleted.</summary>
    [Range(BookingPage.MinGuestDataDays, BookingPage.MaxGuestDataDays)]
    public int GuestDataDays { get; set; } = 90;

    /// <summary>Days after booking until the guest's network address is deleted; 0 = never stored, which also ends the limit below.</summary>
    [Range(0, 365)]
    public int IpDays { get; set; } = 90;

    /// <summary>Appointments one network address can book within 24 hours, on all pages together.</summary>
    [Range(1, 10_000)]
    public int MaxPerIpPerDay { get; set; } = 20;
}
