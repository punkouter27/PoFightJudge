using PoFightJudge.Api.Common;
using PoFightJudge.Api.Features.Profiles;
using PoFightJudge.Integration.Support;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.TestSupport;

namespace PoFightJudge.Integration;

[Collection(AzureStorageCollection.Name)]
public class ProfileImageServiceTests(AzureStorageFixture storage)
{
    private ProfileImageService Sut()
    {
        Skip.IfNot(storage.IsAvailable, storage.Unavailable);
        return new ProfileImageService(storage.Blobs, new StorageContainers("test-audio", "test-faces", "test-ttscache"));
    }

    [SkippableFact]
    public async Task Store_get_and_delete_round_trip_through_the_faces_container()
    {
        var sut = Sut();
        var id = ProfileId.From("IMG");
        var png = TestPng.Solid(ProfileImageService.Size, ProfileImageService.Size);
        using var source = new MemoryStream(png);

        (await sut.GetFaceAsync(id)).Should().BeNull("nothing stored yet");

        var stored = await sut.StoreFaceAsync(id, source);
        stored.IsSuccess.Should().BeTrue(stored.Error);
        stored.Value.Should().Be("IMG.png");

        var face = await sut.GetFaceAsync(id);
        face.Should().NotBeNull();
        face!.ContentType.Should().Be(ProfileImageService.ContentType);
        face.Bytes.ToArray().Should().Equal(png);

        await sut.DeleteFaceAsync(id);
        (await sut.GetFaceAsync(id)).Should().BeNull();
        await sut.DeleteFaceAsync(id);
    }

    [SkippableFact]
    public async Task A_rejected_upload_stores_nothing()
    {
        var sut = Sut();
        var id = ProfileId.From("BAD");
        using var text = new MemoryStream("definitely not an image"u8.ToArray());

        var stored = await sut.StoreFaceAsync(id, text);

        stored.IsSuccess.Should().BeFalse();
        (await sut.GetFaceAsync(id)).Should().BeNull();
    }
}
