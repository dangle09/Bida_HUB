using System.ComponentModel.DataAnnotations;

namespace QuanLyQuanBida.ViewModels
{
    public class ForgotPasswordViewModel
    {
        public int Step { get; set; } = 1;

        [Required(ErrorMessage = "Vui lòng nhập Email tài khoản nhân viên.")]
        [EmailAddress(ErrorMessage = "Địa chỉ Email không đúng định dạng.")]
        [Display(Name = "Email nhân viên")]
        public string Email { get; set; } = string.Empty;

        [Display(Name = "Mã OTP 6 số")]
        public string? OtpCode { get; set; }

        [Display(Name = "Mật khẩu mới")]
        public string? NewPassword { get; set; }

        [Display(Name = "Xác nhận mật khẩu mới")]
        public string? ConfirmPassword { get; set; }
    }
}
