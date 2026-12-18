using Microsoft.AspNetCore.Http;
using Xunit;

public sealed class BusinessRulesTests
{
    [Theory]
    [InlineData(2028, 2, 31, 1, 29, 29)]
    [InlineData(2027, 2, 31, 1, 28, 28)]
    [InlineData(2027, 6, 1, 12, 30, 12)]
    [InlineData(2027, 6, 27, 1, 20, 20)]
    public void DueDateFitsMonthAndRental(int year, int month, int billingDay, int start, int end, int expected)
    {
        Assert.Equal(new DateOnly(year, month, expected), RentalCalendar.DueDate(
            new DateOnly(year, month, 1), billingDay, new DateOnly(year, month, start), new DateOnly(year, month, end)));
    }

    [Theory]
    [InlineData(1, 2, true, false, true)]
    [InlineData(1, 2, false, true, false)]
    [InlineData(2, 7, false, true, true)]
    [InlineData(3, 7, true, true, false)]
    [InlineData(4, 3, false, false, true)]
    [InlineData(4, 5, true, true, false)]
    [InlineData(4, 5, false, false, true)]
    [InlineData(5, 3, true, true, false)]
    public void RequestTransitionRequiresCorrectActorAndState(int from, int to, bool owner, bool author, bool expected) =>
        Assert.Equal(expected, RequestApi.CanTransition(from, to, owner, author));

    [Theory]
    [InlineData("../house.pdf", "house.pdf")]
    [InlineData("C:\\private\\акт.pdf", "акт.pdf")]
    [InlineData("..", "document")]
    public void FileNamesHaveNoParentPaths(string input, string expected) => Assert.Equal(expected, GridStorage.SafeName(input));

    [Theory]
    [InlineData("x.pdf", "application/pdf", "%PDF-1.6", false, "application/pdf")]
    [InlineData("x.pdf", "image/png", "%PDF-1.6", false, null)]
    [InlineData("x.png", "image/png", "%PDF-1.6", false, null)]
    [InlineData("x.pdf", "application/pdf", "%PDF-1.6", true, null)]
    public async Task ValidatesFileSignatureAndMime(string name, string mime, string body, bool photo, string? expected)
    {
        await using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(body));
        var file = new FormFile(stream, 0, stream.Length, "file", name) { Headers = new HeaderDictionary(), ContentType = mime };
        Assert.Equal(expected, await GridStorage.Validate(file, photo, CancellationToken.None));
    }

    [Theory]
    [InlineData("Landlord", "Very-Long-Password!", "Very-Long-Password!", true)]
    [InlineData("Tenant", "Very-Long-Password!", "Different-Password!", false)]
    [InlineData("Admin", "Very-Long-Password!", "Very-Long-Password!", false)]
    [InlineData("Tenant", "123", "123", false)]
    public void RegistrationEnforcesRoleAndPassword(string role, string password, string confirmation, bool valid)
    {
        var input = new RegisterInput("demo@example.test", password, confirmation, role, "Иван", "Тестов", null, null);
        Assert.Equal(valid, new RegisterValidator().Validate(input).IsValid);
    }
}
