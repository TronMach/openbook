using OpenBook.Application.Companies;
using OpenBook.Application.Payroll;

namespace OpenBook.Web.Security;

/// <summary>
/// Hides what people are paid from every read of the books in a request of someone without payroll access
/// (<see cref="IPayrollSight"/>). <see cref="Operations"/> does the same for each interactive action.
/// </summary>
public sealed class PayrollSightMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext http, IPayrollSight sight)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!AuthClaims.SeesPayroll(http.User))
            sight.Hide();
        return next(http);
    }
}
