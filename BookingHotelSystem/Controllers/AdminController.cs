using BookingHotelSystem.Data;
using BookingHotelSystem.Filters;
using BookingHotelSystem.Helpers;
using BookingHotelSystem.Models;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BookingHotelSystem.Controllers
{
    // satu page khas untuk Admin sahaja
    //   Tab 1 - Reports : jana laporan tempahan (mingguan, bulanan, julat bulan, tarikh tersuai)
    //   Tab 2 - Rooms   : urus bilik (tambah bilik baru, edit maklumat bilik)
    [AdminOnly]
    public class AdminController : Controller
    {
        private const int DemoBookingCount = 20;
        private const string DemoUserEmail = "report-demo-data@hotel.local";
        private const string DemoUserName = "DEMO DATA - Guest";
        private readonly ApplicationDbContext _context;

        public AdminController(ApplicationDbContext context)
        {
            _context = context;
        }

        // ---------- Halaman Admin Panel + jana laporan ----------
        public async Task<IActionResult> Index(
            string? tab, string? type, string? basis,
            DateTime? date, int? year, int? month, int? fromMonth, int? toMonth,
            DateTime? fromDate, DateTime? toDate)
        {
            var vm = new AdminPanelViewModel();
            vm.Rooms = await _context.Rooms.OrderBy(r => r.RoomNumber).ToListAsync();

            // Tab mana yang dibuka: kalau tekan Generate = tab laporan, kalau balik dari edit bilik = tab bilik
            vm.ActiveTab = (type == null && tab == "rooms") ? "rooms" : "report";

            // Kalau belum tekan Generate, akan keluar page kosong sahaja
            if (type == null) return View(vm);

            // Isi semula borang
            vm.Type = type;
            vm.Basis = basis == "checkin" ? "checkin" : "created";
            vm.Date = date ?? vm.Date;
            vm.Year = year ?? vm.Year;
            vm.Month = month ?? vm.Month;
            vm.FromMonth = fromMonth ?? vm.FromMonth;
            vm.ToMonth = toMonth ?? vm.ToMonth;
            vm.FromDate = fromDate ?? vm.FromDate;
            vm.ToDate = toDate ?? vm.ToDate;

            if (!TryGetReportPeriod(vm, out var start, out var end, out var title, out var error))
            {
                vm.Error = error;
                return View(vm);
            }

            bool byCheckIn = vm.Basis == "checkin";
            var list = await GetBookings(start, end, byCheckIn).ToListAsync();

            // 3. Kira jumlah
            var report = new ReportResult
            {
                Title = title,
                BasisLabel = byCheckIn ? "Check-in date" : "Booking date",
                TotalBookings = list.Count,
                CancelledBookings = list.Count(b => b.Status == BookingStatus.Cancelled),
                Revenue = list.Where(b => BookingStatus.CountsAsRevenue(b.Status)).Sum(b => b.TotalPrice),
                Bookings = list
            };
            report.ActiveBookings = report.TotalBookings - report.CancelledBookings;

            foreach (var s in BookingStatus.All)
            {
                report.StatusCounts[s] = list.Count(b => b.Status == s);
            }

            // 4. Jadual ringkasan: kumpul ikut hari (tempoh pendek) atau ikut bulan (tempoh panjang)
            bool groupByMonth = (end - start).TotalDays > 62;
            report.GroupLabel = groupByMonth ? "Month" : "Day";

            report.Rows = list
                .GroupBy(b =>
                {
                    var dt = byCheckIn ? b.CheckInDate : b.CreatedAt;
                    return groupByMonth ? new DateTime(dt.Year, dt.Month, 1) : dt.Date;
                })
                .OrderBy(g => g.Key)
                .Select(g => new ReportRow
                {
                    Label = groupByMonth ? g.Key.ToString("MMMM yyyy") : g.Key.ToString("ddd, dd MMM yyyy"),
                    Bookings = g.Count(),
                    Cancelled = g.Count(b => b.Status == BookingStatus.Cancelled),
                    Revenue = g.Where(b => BookingStatus.CountsAsRevenue(b.Status)).Sum(b => b.TotalPrice)
                })
                .ToList();

            vm.Report = report;
            return View(vm);
        }

        public async Task<IActionResult> ExportBookings(
            string? type, string? basis,
            DateTime? date, int? year, int? month, int? fromMonth, int? toMonth,
            DateTime? fromDate, DateTime? toDate)
        {
            var vm = new AdminPanelViewModel
            {
                Type = type ?? string.Empty,
                Basis = basis == "checkin" ? "checkin" : "created",
                Date = date ?? DateTime.Today,
                Year = year ?? DateTime.Today.Year,
                Month = month ?? DateTime.Today.Month,
                FromMonth = fromMonth ?? 1,
                ToMonth = toMonth ?? DateTime.Today.Month,
                FromDate = fromDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
                ToDate = toDate ?? DateTime.Today
            };

            if (!TryGetReportPeriod(vm, out var start, out var end, out var title, out var error))
                return BadRequest(error);

            var bookings = await GetBookings(start, end, vm.Basis == "checkin").ToListAsync();
            using var workbook = new XLWorkbook();
            var sheet = workbook.Worksheets.Add("Bookings");

            sheet.Cell(1, 1).Value = title;
            sheet.Cell(2, 1).Value = $"Filtered by: {(vm.Basis == "checkin" ? "Check-in date" : "Booking date")}";

            string[] headers =
            {
                "Booking ID", "Booking date", "Guest", "Room",
                "Check-in", "Check-out", "Total (RM)", "Status"
            };
            for (var column = 0; column < headers.Length; column++)
                sheet.Cell(4, column + 1).Value = headers[column];

            for (var index = 0; index < bookings.Count; index++)
            {
                var booking = bookings[index];
                var row = index + 5;
                sheet.Cell(row, 1).Value = booking.Id;
                sheet.Cell(row, 2).Value = booking.CreatedAt;
                sheet.Cell(row, 3).Value = booking.User?.Name ?? string.Empty;
                sheet.Cell(row, 4).Value = booking.Room?.RoomNumber ?? string.Empty;
                sheet.Cell(row, 5).Value = booking.CheckInDate;
                sheet.Cell(row, 6).Value = booking.CheckOutDate;
                sheet.Cell(row, 7).Value = booking.TotalPrice;
                sheet.Cell(row, 8).Value = booking.Status;
            }

            var lastRow = Math.Max(4, bookings.Count + 4);
            var header = sheet.Range(4, 1, 4, headers.Length);
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.LightGray;
            if (bookings.Count > 0)
            {
                sheet.Range(5, 2, lastRow, 2).Style.DateFormat.Format = "dd mmm yyyy";
                sheet.Range(5, 5, lastRow, 6).Style.DateFormat.Format = "dd mmm yyyy";
                sheet.Range(5, 7, lastRow, 7).Style.NumberFormat.Format = "#,##0.00";
            }
            sheet.Range(4, 1, lastRow, headers.Length).SetAutoFilter();
            sheet.SheetView.FreezeRows(4);
            sheet.Columns(1, headers.Length).AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var fileName = $"bookings-report-{start:yyyy-MM-dd}-to-{end.AddDays(-1):yyyy-MM-dd}.xlsx";
            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateDemoBookings(
            string? type, string? basis,
            DateTime? date, int? year, int? month, int? fromMonth, int? toMonth,
            DateTime? fromDate, DateTime? toDate)
        {
            var vm = CreateReportViewModel(type, basis, date, year, month, fromMonth, toMonth, fromDate, toDate);
            if (!TryGetReportPeriod(vm, out var start, out var end, out _, out var error))
            {
                TempData["Error"] = error;
                return RedirectToReport(vm);
            }

            var rooms = await _context.Rooms.OrderBy(r => r.RoomNumber).ToListAsync();
            if (rooms.Count == 0)
            {
                TempData["Error"] = "Add at least one room before generating demo bookings.";
                return RedirectToReport(vm);
            }

            var demoUser = await _context.Users.SingleOrDefaultAsync(u => u.Email == DemoUserEmail);
            if (demoUser != null && (demoUser.Name != DemoUserName || demoUser.Role != "User"))
            {
                TempData["Error"] = "The reserved demo account already exists with different details. No bookings were changed.";
                return RedirectToReport(vm);
            }

            await using var transaction = await _context.Database.BeginTransactionAsync();
            if (demoUser == null)
            {
                demoUser = new User
                {
                    Name = DemoUserName,
                    Email = DemoUserEmail,
                    PasswordHash = PasswordHelper.Hash(Guid.NewGuid().ToString("N")),
                    Role = "User"
                };
                _context.Users.Add(demoUser);
                await _context.SaveChangesAsync();
            }

            var previousBookingIds = await _context.Bookings
                .Where(b => b.UserId == demoUser.Id)
                .Select(b => b.Id)
                .ToListAsync();
            if (previousBookingIds.Count > 0)
            {
                var previousRequests = await _context.RoomServiceRequests
                    .Where(r => previousBookingIds.Contains(r.BookingId))
                    .ToListAsync();
                _context.RoomServiceRequests.RemoveRange(previousRequests);

                var previousBookings = await _context.Bookings
                    .Where(b => previousBookingIds.Contains(b.Id))
                    .ToListAsync();
                _context.Bookings.RemoveRange(previousBookings);
            }

            var lastDateOffset = Math.Max(0, (end.Date - start.Date).Days - 1);
            var statuses = new[]
            {
                BookingStatus.Pending,
                BookingStatus.Paid,
                BookingStatus.CheckedIn,
                BookingStatus.CheckedOut,
                BookingStatus.Cancelled
            };

            for (var index = 0; index < DemoBookingCount; index++)
            {
                var bookingDate = start.Date.AddDays(lastDateOffset * index / (DemoBookingCount - 1));
                var room = rooms[index % rooms.Count];
                var nights = index % 5 + 1;
                _context.Bookings.Add(new Booking
                {
                    UserId = demoUser.Id,
                    RoomId = room.Id,
                    CreatedAt = bookingDate.AddHours(9).AddMinutes(index),
                    CheckInDate = bookingDate,
                    CheckOutDate = bookingDate.AddDays(nights),
                    TotalPrice = room.Price * nights,
                    Status = statuses[index % statuses.Length]
                });
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["Success"] = $"Generated {DemoBookingCount} demo bookings for {start:dd MMM yyyy} to {end.AddDays(-1):dd MMM yyyy}.";
            return RedirectToReport(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearDemoBookings(
            string? type, string? basis,
            DateTime? date, int? year, int? month, int? fromMonth, int? toMonth,
            DateTime? fromDate, DateTime? toDate)
        {
            var vm = CreateReportViewModel(type, basis, date, year, month, fromMonth, toMonth, fromDate, toDate);
            var demoUser = await _context.Users.SingleOrDefaultAsync(u => u.Email == DemoUserEmail);

            if (demoUser != null && (demoUser.Name != DemoUserName || demoUser.Role != "User"))
            {
                TempData["Error"] = "The reserved demo account has different details. No data was removed.";
                return RedirectToReport(vm);
            }

            if (demoUser == null)
            {
                TempData["Success"] = "There is no demo data to clear.";
                return RedirectToReport(vm);
            }

            var demoBookings = await _context.Bookings.Where(b => b.UserId == demoUser.Id).ToListAsync();
            var demoBookingIds = demoBookings.Select(b => b.Id).ToList();
            var demoRequests = await _context.RoomServiceRequests
                .Where(r => demoBookingIds.Contains(r.BookingId))
                .ToListAsync();

            _context.RoomServiceRequests.RemoveRange(demoRequests);
            _context.Bookings.RemoveRange(demoBookings);
            _context.Users.Remove(demoUser);
            await _context.SaveChangesAsync();

            TempData["Success"] = "Demo bookings cleared.";
            return RedirectToReport(vm);
        }

        private static AdminPanelViewModel CreateReportViewModel(
            string? type, string? basis,
            DateTime? date, int? year, int? month, int? fromMonth, int? toMonth,
            DateTime? fromDate, DateTime? toDate)
        {
            return new AdminPanelViewModel
            {
                Type = type ?? string.Empty,
                Basis = basis == "checkin" ? "checkin" : "created",
                Date = date ?? DateTime.Today,
                Year = year ?? DateTime.Today.Year,
                Month = month ?? DateTime.Today.Month,
                FromMonth = fromMonth ?? 1,
                ToMonth = toMonth ?? DateTime.Today.Month,
                FromDate = fromDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
                ToDate = toDate ?? DateTime.Today
            };
        }

        private IActionResult RedirectToReport(AdminPanelViewModel vm)
        {
            return RedirectToAction(nameof(Index), new
            {
                type = vm.Type,
                basis = vm.Basis,
                date = vm.Date,
                year = vm.Year,
                month = vm.Month,
                fromMonth = vm.FromMonth,
                toMonth = vm.ToMonth,
                fromDate = vm.FromDate,
                toDate = vm.ToDate
            });
        }

        private IQueryable<Booking> GetBookings(DateTime start, DateTime end, bool byCheckIn)
        {
            var query = _context.Bookings.Include(b => b.Room).Include(b => b.User).AsQueryable();
            return (byCheckIn
                    ? query.Where(b => b.CheckInDate >= start && b.CheckInDate < end)
                    : query.Where(b => b.CreatedAt >= start && b.CreatedAt < end))
                .OrderBy(b => b.Id);
        }

        private static bool TryGetReportPeriod(
            AdminPanelViewModel vm,
            out DateTime start,
            out DateTime end,
            out string title,
            out string? error)
        {
            start = default;
            end = default;
            title = string.Empty;
            error = null;

            if (vm.Year < 2000 || vm.Year > 2100 ||
                vm.Month < 1 || vm.Month > 12 ||
                vm.FromMonth < 1 || vm.FromMonth > 12 ||
                vm.ToMonth < 1 || vm.ToMonth > 12)
            {
                error = "Please enter a valid year and month.";
                return false;
            }

            switch (vm.Type)
            {
                case "weekly":
                    int diff = ((int)vm.Date.DayOfWeek + 6) % 7;
                    start = vm.Date.Date.AddDays(-diff);
                    end = start.AddDays(7);
                    title = $"Weekly Report ({start:dd MMM yyyy} - {end.AddDays(-1):dd MMM yyyy})";
                    return true;

                case "monthly":
                    start = new DateTime(vm.Year, vm.Month, 1);
                    end = start.AddMonths(1);
                    title = $"Monthly Report ({start:MMMM yyyy})";
                    return true;

                case "range":
                    if (vm.ToMonth < vm.FromMonth)
                    {
                        error = "'To month' must be the same as or after 'From month'.";
                        return false;
                    }
                    start = new DateTime(vm.Year, vm.FromMonth, 1);
                    end = new DateTime(vm.Year, vm.ToMonth, 1).AddMonths(1);
                    title = $"Report {start:MMMM} - {end.AddDays(-1):MMMM yyyy}";
                    return true;

                case "custom":
                    if (vm.ToDate.Date < vm.FromDate.Date)
                    {
                        error = "'To date' must be the same as or after 'From date'.";
                        return false;
                    }
                    start = vm.FromDate.Date;
                    end = vm.ToDate.Date.AddDays(1);
                    title = $"Report ({start:dd MMM yyyy} - {end.AddDays(-1):dd MMM yyyy})";
                    return true;

                default:
                    error = "Please choose a report type.";
                    return false;
            }
        }

        // ---------- Tambah bilik baru ----------
        public IActionResult CreateRoom()
        {
            return View(new Room());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateRoom([Bind("RoomNumber,RoomType,Price,IsAvailable")] Room room)
        {
            // Nombor bilik tak boleh sama
            if (await _context.Rooms.AnyAsync(r => r.RoomNumber == room.RoomNumber))
            {
                ModelState.AddModelError("RoomNumber", "This room number already exists.");
            }

            if (!ModelState.IsValid) return View(room);

            _context.Rooms.Add(room);
            await _context.SaveChangesAsync();

            TempData["Success"] = "Room added.";
            return RedirectToAction(nameof(Index), new { tab = "rooms" });
        }

        // ---------- Edit maklumat bilik ----------
        public async Task<IActionResult> EditRoom(int id)
        {
            var room = await _context.Rooms.FindAsync(id);
            if (room == null) return NotFound();

            return View(room);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditRoom(int id, [Bind("Id,RoomNumber,RoomType,Price,IsAvailable")] Room room)
        {
            if (id != room.Id) return NotFound();

            if (await _context.Rooms.AnyAsync(r => r.RoomNumber == room.RoomNumber && r.Id != room.Id))
            {
                ModelState.AddModelError("RoomNumber", "This room number already exists.");
            }

            if (!ModelState.IsValid) return View(room);

            _context.Rooms.Update(room);
            await _context.SaveChangesAsync();

            TempData["Success"] = "Room updated.";
            return RedirectToAction(nameof(Index), new { tab = "rooms" });
        }
    }
}
