using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace VoiceFoundry.Web.Pages.Account;

[AllowAnonymous]
public sealed class LoginModel : PageModel
{
    [BindProperty]
    public LoginInput Input { get; set; } = new();

    public bool IsAuthenticationRequired =>
        Program.IsAuthenticationRequired(HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>(),
            HttpContext.RequestServices.GetRequiredService<IConfiguration>());

    public IActionResult OnGet(string? returnUrl = null)
    {
        if (!IsAuthenticationRequired)
            return RedirectToPage("/Index");

        Input.ReturnUrl = returnUrl;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!IsAuthenticationRequired)
            return RedirectToPage("/Index");

        if (!ModelState.IsValid || !Program.IsConfiguredPasswordValid(
                HttpContext.RequestServices.GetRequiredService<IConfiguration>(), Input.Password))
        {
            ModelState.AddModelError(string.Empty, "The management password is not valid.");
            return Page();
        }

        await HttpContext.SignInAsync(
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme,
            Program.CreateAdministratorPrincipal(Input.UserName));

        return LocalRedirect(Input.ReturnUrl ?? Url.Page("/Index")!);
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToPage("/Account/Login");
    }

    public sealed class LoginInput
    {
        [Required]
        public string UserName { get; set; } = "administrator";

        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public string? ReturnUrl { get; set; }
    }
}
