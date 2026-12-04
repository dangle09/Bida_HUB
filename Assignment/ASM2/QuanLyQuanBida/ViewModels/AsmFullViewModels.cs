using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using System;
using System.Collections.Generic;

namespace QuanLyQuanBida.ViewModels
{
    // =========================================================================
    // 1. WEB VÃNG LAI (HOME PAGE) VIEWMODELS - ĐỒNG BỘ 100% SQL SERVER
    // =========================================================================
    public class HomePricingCardViewModel
    {
        public int TableTypeId { get; set; }
        public string Name { get; set; } = "";
        public decimal DayPrice { get; set; }
        public decimal NightPrice { get; set; }
        public string DaySlotText { get; set; } = "08:00 - 17:00";
        public string NightSlotText { get; set; } = "17:00 - 08:00";
        public int TotalTables { get; set; }
        public int AvailableTables { get; set; }
        public bool IsFeatured { get; set; }
        public int SlotCount { get; set; }
        public List<string> ExtraSlots { get; set; } = new();
    }

    public class HomeMenuItemViewModel
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string CategoryCode { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public string? Image { get; set; }
        public int StockQuantity { get; set; }
        public int ReorderLevel { get; set; }
        public string StockBadgeText => StockQuantity <= 0 ? "Tạm hết" : StockQuantity <= ReorderLevel ? "Sắp hết" : "Sẵn sàng";
        public string StockBadgeCss => StockQuantity <= 0 ? "text-danger" : StockQuantity <= ReorderLevel ? "text-warning" : "text-success";
    }

    public class HomeMatchPreviewViewModel
    {
        public string RoundName { get; set; } = "";
        public string FormatBo { get; set; } = "BO1";
        public string TableName { get; set; } = "";
        public string Player1Name { get; set; } = "";
        public string Player2Name { get; set; } = "";
        public int Score1 { get; set; }
        public int Score2 { get; set; }
        public string Status { get; set; } = "";
        public DateTime MatchTime { get; set; }
        public bool IsByeMatch { get; set; }
        public int? Player1WinRate { get; set; }
        public int? Player2WinRate { get; set; }
        public string AiReasoning { get; set; } = "";
    }

    public class HomeTournamentOptionViewModel
    {
        public int Id { get; set; }
        public string TournamentName { get; set; } = "";
        public decimal EntryFee { get; set; }
        public decimal TotalPrize { get; set; }
        public string Status { get; set; } = "";
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int ParticipantCount { get; set; }
        public int MaxParticipants { get; set; } = 40;
        public string FormatNote { get; set; } = "";
        public string RulesHtml { get; set; } = "";
        public string TournamentKind { get; set; } = "StandardBracket";
        public bool IsFull => ParticipantCount >= MaxParticipants;
        public bool IsOpenForRegistration =>
            string.Equals(Status, "Đang mở đăng ký", StringComparison.OrdinalIgnoreCase) && !IsFull;
    }

    public class HomePageViewModel
    {
        public ClubSettingsModel Settings { get; set; } = new();
        public int TotalTables { get; set; }
        public int AvailableTables { get; set; }
        public int PlayingTables { get; set; }
        public int TotalCustomers { get; set; }
        public int ActiveMenuCount { get; set; }

        public List<HomePricingCardViewModel> PricingCards { get; set; } = new();
        public List<TableType> TableTypes { get; set; } = new();
        public List<BilliardTable> AvailableTableList { get; set; } = new();
        public List<Promotion> ActivePromotions { get; set; } = new();
        public List<HomeMenuItemViewModel> FnbItems { get; set; } = new();
        public List<HomeMenuItemViewModel> ShopItems { get; set; } = new();

        public Tournament? FeaturedTournament { get; set; }
        public List<Tournament> OpenTournaments { get; set; } = new();
        public List<HomeTournamentOptionViewModel> TournamentOptions { get; set; } = new();
        public int FeaturedParticipantCount { get; set; }
        public int FeaturedMaxParticipants { get; set; } = 40;
        public string FeaturedTournamentKind { get; set; } = "StandardBracket";
        public string FeaturedFormatNote { get; set; } = "";
        public string FeaturedRulesHtml { get; set; } = "";
        public List<HomeMatchPreviewViewModel> RecentTournamentMatches { get; set; } = new();
        public string DepositVietQrUrl { get; set; } = "";
    }

    // =========================================================================
    // 2. POS SƠ ĐỒ BÀN THỜI GIAN THỰC VIEWMODELS
    // =========================================================================
    public class PosOrderLineViewModel
    {
        public int DetailId { get; set; }
        public int ServiceItemId { get; set; }
        public string ItemName { get; set; } = "";
        public string Unit { get; set; } = "";
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class PosReservationRowViewModel
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string CustomerPhone { get; set; } = "";
        public int BilliardTableId { get; set; }
        public string TableCode { get; set; } = "";
        public string TableName { get; set; } = "";
        public string TableTypeName { get; set; } = "";
        public DateTime ArrivalTime { get; set; }
        public int GuestCount { get; set; }
        public decimal Deposit { get; set; }
        public bool DepositVerified { get; set; }
        public string DepositMethod { get; set; } = "";
        public string DepositTxnCode { get; set; } = "";
        public int GraceMinutes { get; set; } = 15;
        public string BookingSource { get; set; } = "Web Khách";
        public string? Notes { get; set; }
        public string Status { get; set; } = "";
    }

    public class PosFullTableCardViewModel
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public int AreaId { get; set; }
        public string AreaCode { get; set; } = "";
        public string AreaName { get; set; } = "";
        public int TableTypeId { get; set; }
        public string TableTypeName { get; set; } = "";
        public string TypeKey { get; set; } = "pool";
        public decimal CurrentHourlyRate { get; set; }
        public string Status { get; set; } = "";

        // Active Invoice fields
        public int? ActiveInvoiceId { get; set; }
        public string? ActiveInvoiceCode { get; set; }
        public int? ActiveCustomerId { get; set; }
        public string? ActiveCustomerName { get; set; }
        public string? ActiveCustomerPhone { get; set; }
        public string ActiveOpenerName { get; set; } = "";
        public string? ActiveCustomerTier { get; set; }
        public decimal ActiveCustomerDiscountRate { get; set; }
        public decimal ActiveCustomerBalance { get; set; }
        public bool ActiveCustomerIsOfficial { get; set; }
        public DateTime? StartTime { get; set; }
        public decimal SnapshotTableAmount { get; set; }
        public decimal AccruedTableAmount { get; set; }
        public decimal ServiceAmount { get; set; }
        public decimal DepositCredit { get; set; }
        public decimal EstimatedTotal => Math.Max(0m, AccruedTableAmount + ServiceAmount - DepositCredit);
        public List<PosOrderLineViewModel> OrderLines { get; set; } = new();

        // Pending Reservation for reserved table
        public PosReservationRowViewModel? NextReservation { get; set; }
    }

    public class PosFullPageViewModel
    {
        public ClubSettingsModel Settings { get; set; } = new();
        public List<PosFullTableCardViewModel> Tables { get; set; } = new();
        public List<TableArea> Areas { get; set; } = new();
        public List<TableType> TableTypes { get; set; } = new();
        public List<TimeSlotRowViewModel> TimeSlots { get; set; } = new();
        public List<Customer> Customers { get; set; } = new();
        public Dictionary<int, string> TierNameById { get; set; } = new();
        public Dictionary<int, decimal> TierDiscountById { get; set; } = new();
        public Dictionary<int, MembershipTier> TierById { get; set; } = new();
        public List<ServiceItem> MenuItems { get; set; } = new();
        public Dictionary<int, string> CategoryNameById { get; set; } = new();
        public Dictionary<int, int> StockByItemId { get; set; } = new();
        public List<PaymentMethod> PaymentMethods { get; set; } = new();
        public List<Promotion> ActivePromotions { get; set; } = new();
        public List<PosReservationRowViewModel> PendingReservations { get; set; } = new();
        public List<User> StaffList { get; set; } = new();
        public List<Shift> Shifts { get; set; } = new();
        public Shift? CurrentShift { get; set; }

        public int TotalTables { get; set; }
        public int PlayingTables { get; set; }
        public int AvailableTables { get; set; }
        public int ReservedTables { get; set; }
        public int MaintenanceTables { get; set; }
        public decimal TodayRevenue { get; set; }
        public decimal TodayCashRevenue { get; set; }
        public decimal TodayQrRevenue { get; set; }
        public decimal TodayCardRevenue { get; set; }
        public decimal TodayWalletRevenue { get; set; }
        public string TimeSlotsJson { get; set; } = "[]";
        public string PromotionsJson { get; set; } = "[]";
        public List<ReservationAuditEntry> ReservationAudits { get; set; } = new();

        // Quản lý Mở ca / Kết thúc ca làm việc (Admin / Manager / Cashier)
        public int CurrentUserId { get; set; }
        public string CurrentUserDisplayName { get; set; } = "";
        public bool RequiresShiftControl { get; set; }
        public bool IsWaiter { get; set; }
        public bool CanWaiterOperateTables { get; set; } = true;
        public bool CanForceCloseShift { get; set; }
        public PosShiftSessionItem? ActivePosShift { get; set; }
        public bool IsShiftOwnedByCurrentUser { get; set; }
        public bool CanOperateCashPos { get; set; } = true;
        public decimal SuggestedOpeningCash { get; set; } = 1000000m;
        public LiveShiftSummary ActiveShiftSummary { get; set; } = new();
        public List<ShiftHandoverPlayingTableItem> HandoverPlayingTables { get; set; } = new();
        public AttendanceRulesConfig AttendanceRules { get; set; } = new();
        public string? ScheduleGuardNotice { get; set; }
        public bool IsScheduleGuardBlocked { get; set; }
    }

    // =========================================================================
    // 3. GIẢI ĐẤU VIEWMODELS (Tournaments + TournamentParticipants + Matches)
    // =========================================================================
    public class TournamentParticipantRowViewModel
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string CustomerCode { get; set; } = "";
        public string FullName { get; set; } = "";
        public string PhoneNumber { get; set; } = "";
        public string TierName { get; set; } = "";
        public int? SeedNumber { get; set; }
        public DateTime RegisteredDate { get; set; }
        public int? FinalRank { get; set; }
        public bool IsFeePaid { get; set; }
        public string PaymentMethod { get; set; } = "Chờ thu tại quầy";
        public decimal AmountPaid { get; set; }
        public DateTime? PaidAt { get; set; }
        public int? InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = "";
        public string RankNote { get; set; } = "";
        public string ClubName { get; set; } = "";
        public string ChallengeResult { get; set; } = "";
        public string AssignedMatchText { get; set; } = "";
        public string PreferredPaymentMethod { get; set; } = "";
    }

    public class TournamentMatchRowViewModel
    {
        public int Id { get; set; }
        public int TournamentId { get; set; }
        public int BilliardTableId { get; set; }
        public string TableName { get; set; } = "";
        public string RoundName { get; set; } = "";
        public string FormatBo { get; set; } = "BO1";
        public int WinsRequired { get; set; } = 1;
        public int Player1Id { get; set; }
        public string Player1Name { get; set; } = "";
        public int Player2Id { get; set; }
        public string Player2Name { get; set; } = "";
        public int ScorePlayer1 { get; set; }
        public int ScorePlayer2 { get; set; }
        public int? WinnerId { get; set; }
        public string WinnerName { get; set; } = "";
        public DateTime MatchTime { get; set; }
        public string Status { get; set; } = "";
        public bool IsWaitingOpponent => Player2Id <= 0 && !IsByeMatch;
        public bool IsByeMatch { get; set; }
        public int? Player1WinRate { get; set; }
        public int? Player2WinRate { get; set; }
        public string Player1FormTag { get; set; } = "";
        public string Player2FormTag { get; set; } = "";
        public string AiReasoning { get; set; } = "";
        public int WinMargin => Math.Abs(ScorePlayer1 - ScorePlayer2);
    }

    public class TournamentsPageViewModel
    {
        public List<Tournament> AllTournaments { get; set; } = new();
        public Tournament? SelectedTournament { get; set; }
        public List<TournamentParticipantRowViewModel> Participants { get; set; } = new();
        public List<TournamentMatchRowViewModel> Matches { get; set; } = new();
        public List<Customer> AvailableCustomers { get; set; } = new();
        public List<BilliardTable> Tables { get; set; } = new();
        public Dictionary<int, MembershipTier> TierById { get; set; } = new();
        public Dictionary<int, string> TableOptionLabelDict { get; set; } = new();
        public int ActiveTournamentCount { get; set; }
        public int TotalParticipantsAll { get; set; }
        public int MaxParticipants { get; set; } = 40;
        public string FormatNote { get; set; } = "";
        public string RulesHtml { get; set; } = "";
        public string TournamentKind { get; set; } = "StandardBracket";
        public decimal TotalCollectedFees { get; set; }
        public int PaidParticipantCount { get; set; }
        public bool HasKnockoutStarted { get; set; }
        public bool HasScoredMatchesInCurrentRound { get; set; }
        public bool CanRedrawOpeningRound { get; set; }
        public bool IsCurrentRoundInProgress { get; set; }
        public bool CanAdvanceNextRoundWithAi { get; set; }
        public bool ShouldPromptSmartDraw { get; set; }
        public string SmartDrawPromptReason { get; set; } = "";
        public string AiOverviewSummary { get; set; } = "";
        public string AiOverviewEngine { get; set; } = "";
        public string AiCurrentStageLabel { get; set; } = "";
        public DateTime? AiOverviewUpdatedAt { get; set; }
        public Dictionary<int, TournamentMetaModel> MetaByTournament { get; set; } = new();
        public Dictionary<int, int> ParticipantCountByTournament { get; set; } = new();
    }

    // =========================================================================
    // 4. AI ASSISTANT VIEWMODELS (AiSessions + AiMessages + AiStates)
    // =========================================================================
    public class AiSessionOwnerInfo
    {
        public string FullName { get; set; } = "";
        public string RoleLabel { get; set; } = "";
    }

    public class AiAssistantPageViewModel
    {
        public AiSession ActiveSession { get; set; } = new();
        public List<AiSession> Sessions { get; set; } = new();
        public List<AiMessage> Messages { get; set; } = new();
        public string CurrentUserName { get; set; } = "Quản trị viên";
        public int CurrentUserId { get; set; }
        public string ActiveSessionOwnerName { get; set; } = "Quản trị viên";
        public string ActiveSessionOwnerRole { get; set; } = "";
        public Dictionary<int, AiSessionOwnerInfo> SessionOwners { get; set; } = new();

        // 4 Real-time intelligence metrics from SQL Server
        public int PlayingTables { get; set; }
        public int TotalTables { get; set; }
        public int VipPlayingTables { get; set; }
        public int VipTotalTables { get; set; }
        public decimal TodayRevenue { get; set; }
        public int TodayInvoiceCount { get; set; }
        public int PendingReservationsCount { get; set; }
        public string TopComboTitle { get; set; } = "";
        public decimal TopComboRevenue { get; set; }
        public int LowStockCount { get; set; }
        public string LowStockSummary { get; set; } = "";
        public int MaintenanceTableCount { get; set; }
        public string MaintenanceSummary { get; set; } = "";
        public int TotalCustomers { get; set; }
        public int VipCount { get; set; }
        public string TopVipName { get; set; } = "";
        public int TopVipPoints { get; set; }
        public string LastTrainedAt { get; set; } = "";
    }

    // =========================================================================
    // 5. SETTINGS, TABLES EXTRAS, STAFF HR, CUSTOMERS EXTRAS, INVENTORY EXTRAS
    // =========================================================================
    public class PointRedeemPackageOption
    {
        public string Code { get; set; } = "";
        public string Category { get; set; } = "";
        public int Points { get; set; }
        public decimal EquivalentVnd { get; set; }
        public string Title { get; set; } = "";
        public string RewardNote { get; set; } = "";
    }

    public class SettingsTierSummaryRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int MinPoints { get; set; }
        public decimal DiscountRate { get; set; }
        public int MemberCount { get; set; }
    }

    public class SettingsPageViewModel
    {
        public ClubSettingsModel Config { get; set; } = new();
        public List<Shift> Shifts { get; set; } = new();
        public List<SettingsTierSummaryRow> TierSummaries { get; set; } = new();
        public int TotalCustomers { get; set; }
        public int PaidInvoicesToday { get; set; }
        public Shift? ActiveShift { get; set; }
        public string PreviewQrUrl { get; set; } = "";
    }

    public class TableMaintenanceRowViewModel
    {
        public int Id { get; set; }
        public int BilliardTableId { get; set; }
        public string TableName { get; set; } = "";
        public string TableStatus { get; set; } = "";
        public string MaintenanceType { get; set; } = "";
        public decimal Cost { get; set; }
        public DateTime MaintenanceDate { get; set; }
        public string? PerformedBy { get; set; }
        public string? Notes { get; set; }
    }

    public class TableTransferRowViewModel
    {
        public int Id { get; set; }
        public int InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = "";
        public string FromTableName { get; set; } = "";
        public string ToTableName { get; set; } = "";
        public DateTime TransferTime { get; set; }
        public string? Notes { get; set; }
    }

    public class WorkScheduleRowViewModel
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string StaffName { get; set; } = "";
        public string RoleName { get; set; } = "";
        public int ShiftId { get; set; }
        public string ShiftName { get; set; } = "";
        public string ShiftWindow { get; set; } = "";
        public decimal BaseHourlyRate { get; set; }
        public decimal HourlyRate { get; set; }
        public DateTime WorkDate { get; set; }
        public string Status { get; set; } = "Chưa vào ca";
        public string? Notes { get; set; }
        public bool IsSubstitute { get; set; }
        public string? SubstituteForName { get; set; }
        public bool IsLateUnlocked { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleTitle { get; set; }
    }

    public class TimekeepingRowViewModel
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string StaffName { get; set; } = "";
        public DateTime WorkDate { get; set; }
        public DateTime CheckInTime { get; set; }
        public DateTime? CheckOutTime { get; set; }
        public decimal? WorkHours { get; set; }
        public int? LateMinutes { get; set; }
        public int? EarlyLeaveMinutes { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleLabel { get; set; }
    }

    public class PayrollRowViewModel
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string StaffName { get; set; } = "";
        public string RoleName { get; set; } = "";
        public int SalaryMonth { get; set; }
        public int SalaryYear { get; set; }
        public decimal TotalHours { get; set; }
        public decimal HourlyRate { get; set; }
        public decimal BaseSalary { get; set; }
        public decimal Allowance { get; set; }
        public decimal Bonus { get; set; }
        public decimal Penalty { get; set; }
        public decimal NetSalary { get; set; }
        public int OutOfScheduleShiftCount { get; set; }
    }

    public class PointTransactionRowViewModel
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string CustomerCode { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string TransactionType { get; set; } = "";
        public int Points { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? Notes { get; set; }
    }

    public class LockerRentalRowViewModel
    {
        public int Id { get; set; }
        public int LockerId { get; set; }
        public string LockerNumber { get; set; } = "";
        public string Area { get; set; } = "";
        public int CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string CustomerPhone { get; set; } = "";
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public decimal MonthlyRent { get; set; }
        public decimal Deposit { get; set; }
        public string Status { get; set; } = "";
    }

    public class InventoryAuditRowViewModel
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string StaffName { get; set; } = "";
        public DateTime AuditDate { get; set; }
        public string? Notes { get; set; }
    }

    public class PersonalScheduleRowViewModel
    {
        public int ScheduleId { get; set; }
        public DateTime WorkDate { get; set; }
        public int ShiftId { get; set; }
        public string ShiftName { get; set; } = "";
        public string ShiftWindow { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal EffectiveHourlyRate { get; set; }
        public string? Notes { get; set; }
        public bool IsSubstitute { get; set; }
        public string? SubstituteForName { get; set; }
        public bool IsLateUnlocked { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleTitle { get; set; }
    }

    public class PersonalScheduleViewModel
    {
        public int UserId { get; set; }
        public string FullName { get; set; } = "";
        public string Username { get; set; } = "";
        public string RoleName { get; set; } = "";
        public string RoleTitleVi { get; set; } = "";
        public decimal BaseHourlyRate { get; set; }
        public DateTime WeekStart { get; set; }
        public List<DateTime> WeekDays { get; set; } = new();
        public List<Shift> Shifts { get; set; } = new();
        public List<PersonalScheduleRowViewModel> WeekSchedules { get; set; } = new();
        public List<Timekeeping> Timekeepings { get; set; } = new();
        public Dictionary<int, QuanLyQuanBida.Utilities.TimekeepingExtraMeta> TimekeepingMetaMap { get; set; } = new();
        public List<Payroll> Payrolls { get; set; } = new();
        public List<StaffPenaltyItem> Penalties { get; set; } = new();
        public PosShiftSessionItem? ActiveOpenPosShift { get; set; }
        public Timekeeping? OpenTimekeeping { get; set; }
        public AttendanceRulesConfig AttendanceRules { get; set; } = new();
        public string ClientNetworkLabel { get; set; } = "Mạng nội bộ CLB";
        public string? SelfCheckInBlockReason { get; set; }
    }

    public class QuickLoginAccountItem
    {
        public int Id { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public string RoleName { get; set; } = "Staff";
        public bool IsActive { get; set; } = true;
    }
}
