using Modulix.Core.Organization;

namespace Modulix.Core.Tests.Organization;

/// <summary>Departman ağacı kuralları (ADR-0026): kök, alt departman, yol, derinlik, tür ve kapatma.</summary>
public class BusinessUnitTests
{
    [Fact]
    public void Root_is_the_center_at_depth_zero_with_its_own_path()
    {
        var root = BusinessUnit.CreateRoot("  Acme Lojistik ");

        Assert.Equal("Acme Lojistik", root.Name);
        Assert.Null(root.ParentId);
        Assert.True(root.IsRoot);
        Assert.Equal(0, root.Depth);
        Assert.Equal(BusinessUnitKinds.Center, root.Kind);
        Assert.True(root.IsActive);
        Assert.Equal($"/{root.Id:N}/", root.Path);
    }

    [Fact]
    public void Child_extends_the_parent_path_and_depth()
    {
        var root = BusinessUnit.CreateRoot("Merkez");
        var dealer = BusinessUnit.CreateChild(root, " Marmara Bayi ", " MRM ", BusinessUnitKinds.Dealer);
        var city = BusinessUnit.CreateChild(dealer, "İstanbul", null, BusinessUnitKinds.Other);

        Assert.Equal(root.Id, dealer.ParentId);
        Assert.Equal("Marmara Bayi", dealer.Name);
        Assert.Equal("MRM", dealer.Code);
        Assert.Equal(1, dealer.Depth);
        Assert.Equal($"{root.Path}{dealer.Id:N}/", dealer.Path);
        Assert.Equal(2, city.Depth);
        Assert.StartsWith(dealer.Path, city.Path);
        Assert.False(city.IsRoot);
    }

    [Fact]
    public void Tree_has_at_most_eight_levels()
    {
        var unit = BusinessUnit.CreateRoot("Merkez");
        for (var depth = 1; depth <= BusinessUnit.MaxDepth; depth++)
        {
            unit = BusinessUnit.CreateChild(unit, $"Seviye {depth}", null, BusinessUnitKinds.Other);
        }

        Assert.Equal(7, BusinessUnit.MaxDepth);
        Assert.Equal(BusinessUnit.MaxDepth, unit.Depth);
        var failure = Assert.Throws<ArgumentException>(() => BusinessUnit.CreateChild(unit, "Çok derin", null, BusinessUnitKinds.Other));
        Assert.Equal("parent", failure.ParamName);
    }

    [Fact]
    public void Closed_parent_cannot_receive_children()
    {
        var root = BusinessUnit.CreateRoot("Merkez");
        var dealer = BusinessUnit.CreateChild(root, "Bayi", null, BusinessUnitKinds.Dealer);
        dealer.Close();

        Assert.False(dealer.IsActive);
        Assert.Throws<ArgumentException>(() => BusinessUnit.CreateChild(dealer, "Alt", null, BusinessUnitKinds.Other));

        dealer.Reopen();
        Assert.True(dealer.IsActive);
        Assert.NotNull(BusinessUnit.CreateChild(dealer, "Alt", null, BusinessUnitKinds.Other));
    }

    [Fact]
    public void Root_cannot_be_closed()
    {
        var root = BusinessUnit.CreateRoot("Merkez");

        Assert.Throws<ArgumentException>(() => root.Close());
        Assert.True(root.IsActive);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_is_required(string? name)
    {
        var root = BusinessUnit.CreateRoot("Merkez");

        Assert.Throws<ArgumentException>(() => BusinessUnit.CreateRoot(name!));
        Assert.Throws<ArgumentException>(() => BusinessUnit.CreateChild(root, name!, null, BusinessUnitKinds.Dealer));
        Assert.Throws<ArgumentException>(() => root.Rename(name!));
    }

    [Fact]
    public void Name_and_code_have_length_limits()
    {
        var root = BusinessUnit.CreateRoot("Merkez");

        Assert.Throws<ArgumentException>(() => root.Rename(new string('a', BusinessUnit.NameMaxLength + 1)));
        root.Rename(new string('a', BusinessUnit.NameMaxLength));
        Assert.Throws<ArgumentException>(() => root.SetCode(new string('1', BusinessUnit.CodeMaxLength + 1)));
        root.SetCode("   ");
        Assert.Null(root.Code);
    }

    [Theory]
    [InlineData("Center")]
    [InlineData("Bilinmeyen")]
    [InlineData("")]
    [InlineData(null)]
    public void Child_kind_must_be_valid_and_cannot_be_the_center(string? kind)
    {
        var root = BusinessUnit.CreateRoot("Merkez");

        Assert.Throws<ArgumentException>(() => BusinessUnit.CreateChild(root, "Bayi", null, kind!));
    }

    [Fact]
    public void Root_kind_stays_the_center()
    {
        var root = BusinessUnit.CreateRoot("Merkez");

        Assert.Throws<ArgumentException>(() => root.SetKind(BusinessUnitKinds.Dealer));
        root.SetKind(BusinessUnitKinds.Center);
        Assert.Equal(BusinessUnitKinds.Center, root.Kind);
    }

    [Fact]
    public void Membership_requires_both_identifiers()
    {
        Assert.Throws<ArgumentException>(() => new BusinessUnitMember(Guid.Empty, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new BusinessUnitMember(Guid.NewGuid(), Guid.Empty));

        var unit = Guid.NewGuid();
        var member = new BusinessUnitMember(unit, Guid.NewGuid());
        Assert.Equal(unit, member.BusinessUnitId);

        var target = Guid.NewGuid();
        member.MoveTo(target);
        Assert.Equal(target, member.BusinessUnitId);
        Assert.Throws<ArgumentException>(() => member.MoveTo(Guid.Empty));
    }

    [Fact]
    public void Path_of_the_deepest_unit_fits_the_column()
    {
        var unit = BusinessUnit.CreateRoot("Merkez");
        for (var depth = 1; depth <= BusinessUnit.MaxDepth; depth++)
        {
            unit = BusinessUnit.CreateChild(unit, $"Seviye {depth}", null, BusinessUnitKinds.Other);
        }

        // 8 seviye x (32 karakterlik kimlik + "/") + baştaki "/" = 265
        Assert.Equal(8 * 33 + 1, unit.Path.Length);
        Assert.True(unit.Path.Length <= BusinessUnit.PathMaxLength);
    }

    [Fact]
    public void MoveTo_recomputes_parent_path_and_depth_and_rebase_updates_descendants()
    {
        var root = BusinessUnit.CreateRoot("Merkez");
        var a = BusinessUnit.CreateChild(root, "A", null, BusinessUnitKinds.Dealer);
        var b = BusinessUnit.CreateChild(root, "B", null, BusinessUnitKinds.Dealer);
        var a1 = BusinessUnit.CreateChild(a, "A1", null, BusinessUnitKinds.Other);
        var a11 = BusinessUnit.CreateChild(a1, "A11", null, BusinessUnitKinds.Other);

        var oldPrefix = a.Path;
        var oldDepth = a.Depth;
        a.MoveTo(b, subtreeHeight: 2);
        foreach (var descendant in new[] { a1, a11 })
        {
            descendant.Rebase(oldPrefix, a.Path, a.Depth - oldDepth);
        }

        Assert.Equal(b.Id, a.ParentId);
        Assert.Equal($"{root.Path}{b.Id:N}/{a.Id:N}/", a.Path);
        Assert.Equal(2, a.Depth);
        Assert.Equal($"{a.Path}{a1.Id:N}/", a1.Path);
        Assert.Equal(3, a1.Depth);
        Assert.Equal($"{a.Path}{a1.Id:N}/{a11.Id:N}/", a11.Path);
        Assert.Equal(4, a11.Depth);
    }

    [Fact]
    public void MoveTo_rejects_root_itself_descendants_closed_targets_and_too_deep_subtrees()
    {
        var root = BusinessUnit.CreateRoot("Merkez");
        var a = BusinessUnit.CreateChild(root, "A", null, BusinessUnitKinds.Dealer);
        var a1 = BusinessUnit.CreateChild(a, "A1", null, BusinessUnitKinds.Other);
        var closed = BusinessUnit.CreateChild(root, "Kapalı", null, BusinessUnitKinds.Other);
        closed.Close();

        Assert.Equal("newParent", Assert.Throws<ArgumentException>(() => root.MoveTo(a)).ParamName);
        Assert.Throws<ArgumentException>(() => a.MoveTo(a));
        Assert.Throws<ArgumentException>(() => a.MoveTo(a1));
        Assert.Throws<ArgumentException>(() => a1.MoveTo(closed));

        var deep = root;
        for (var depth = 1; depth <= BusinessUnit.MaxDepth - 1; depth++)
        {
            deep = BusinessUnit.CreateChild(deep, $"D{depth}", null, BusinessUnitKinds.Other);
        }

        // deep, derinlik 6; yaprak taşınabilir (7), bir alt seviyesi olan alt ağaç taşınamaz (8).
        a1.MoveTo(deep, subtreeHeight: 0);
        Assert.Equal(BusinessUnit.MaxDepth, a1.Depth);
        Assert.Throws<ArgumentException>(() => a.MoveTo(deep, subtreeHeight: 1));
    }

    [Fact]
    public void Contact_fields_are_trimmed_validated_and_blank_becomes_null()
    {
        var unit = BusinessUnit.CreateRoot("Merkez");
        unit.SetContact(" Marmara ", " 0212 000 00 00 ", " Bilgi@Acme.com.tr ", " https://acme.com.tr ", " Adres ");

        Assert.Equal("Marmara", unit.Division);
        Assert.Equal("0212 000 00 00", unit.Phone);
        Assert.Equal("Bilgi@Acme.com.tr", unit.Email);
        Assert.Equal("https://acme.com.tr", unit.Website);
        Assert.Equal("Adres", unit.Address);

        unit.SetContact(" ", "", null, "  ", null);
        Assert.Null(unit.Division);
        Assert.Null(unit.Phone);
        Assert.Null(unit.Email);
        Assert.Null(unit.Website);
        Assert.Null(unit.Address);
    }

    [Theory]
    [InlineData("email", "yok")]
    [InlineData("email", "a@b")]
    [InlineData("email", "a b@c.com")]
    [InlineData("email", "a@@c.com")]
    [InlineData("website", "ftp://x.com")]
    [InlineData("website", "acme.com")]
    [InlineData("website", "javascript:alert(1)")]
    [InlineData("division", "TOO_LONG_DIVISION")]
    [InlineData("phone", "TOO_LONG_PHONE")]
    [InlineData("address", "TOO_LONG_ADDRESS")]
    public void Contact_fields_reject_invalid_values(string field, string value)
    {
        value = value switch
        {
            "TOO_LONG_DIVISION" => new string('a', BusinessUnit.DivisionMaxLength + 1),
            "TOO_LONG_PHONE" => new string('1', BusinessUnit.PhoneMaxLength + 1),
            "TOO_LONG_ADDRESS" => new string('a', BusinessUnit.AddressMaxLength + 1),
            _ => value,
        };
        var unit = BusinessUnit.CreateRoot("Merkez");

        var failure = Assert.Throws<ArgumentException>(() => unit.SetContact(
            field == "division" ? value : null,
            field == "phone" ? value : null,
            field == "email" ? value : null,
            field == "website" ? value : null,
            field == "address" ? value : null));
        Assert.Equal(field, failure.ParamName);
    }

    [Fact]
    public void Manager_can_be_set_and_cleared_but_not_empty_guid()
    {
        var unit = BusinessUnit.CreateRoot("Merkez");
        var manager = Guid.NewGuid();

        unit.SetManager(manager);
        Assert.Equal(manager, unit.ManagerMembershipId);
        unit.SetManager(null);
        Assert.Null(unit.ManagerMembershipId);
        Assert.Throws<ArgumentException>(() => unit.SetManager(Guid.Empty));
    }
}
