using InvoiceApp.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace InvoiceApp.Components.Shared;

/// <summary>Lehtede ühine alus: sisseloginud kasutaja organisatsioon (küpsisest, mitte URL-ist).</summary>
public abstract class OrgComponentBase : ComponentBase
{
    [CascadingParameter]
    private Task<AuthenticationState>? AuthState { get; set; }

    protected async Task<Guid> OrganizationIdAsync()
    {
        if (AuthState is null)
            throw new UnauthorizedAccessException("Autentimise olek puudub.");
        return (await AuthState).User.OrganizationId();
    }
}
