using System.Xml.Linq;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal sealed class DatabaseKeyRepository(IServiceScopeFactory scopes, SocialProtection protection) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SocialDbContext>().DataProtectionKeys.AsNoTracking()
            .AsEnumerable().Select(key => XElement.Parse(protection.Decrypt(key.Payload, key.Id))).ToArray();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SocialDbContext>();
        var key = new EncryptedDataProtectionKey { Label = friendlyName };
        key.Payload = protection.Encrypt(element.ToString(SaveOptions.DisableFormatting), key.Id);
        db.Add(key);
        db.SaveChanges();
    }
}
