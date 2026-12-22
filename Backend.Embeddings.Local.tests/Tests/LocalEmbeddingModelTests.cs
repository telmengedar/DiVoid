using Backend.Services.Embeddings;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// pins the guard of the local model against output which can not be stored
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class LocalEmbeddingModelTests {

    [Test, Parallelizable]
    [Description("An output which is not one row of 768 components is refused with the shape it had.")]
    [TestCase(new[] { 1, 512 }, "[1, 512]")]
    [TestCase(new[] { 2, 768 }, "[2, 768]")]
    [TestCase(new[] { 768 }, "[768]")]
    [TestCase(new[] { 1, 768, 1 }, "[1, 768, 1]")]
    public void FromModelOutput_WrongShape_ThrowsNamingObservedShape(int[] shape, string described) {
        InvalidOperationException? exception = Assert.Throws<InvalidOperationException>(() => LocalEmbeddingModel.FromModelOutput(shape, Enumerable.Repeat(1f, shape.Aggregate(1, (product, size) => product * size)).ToArray()));

        Assert.Multiple(() => {
            Assert.That(exception!.Message, Does.Contain(described));
            Assert.That(exception.Message, Does.Contain("[1, 768]"));
        });
    }


    [Test, Parallelizable]
    [Description("An output of one row of 768 components is scaled to length one.")]
    public void FromModelOutput_ExpectedShape_ReturnsUnitVector() {
        float[] output = Enumerable.Repeat(2f, EmbeddingExpression.Dimensions).ToArray();

        float[] vector = LocalEmbeddingModel.FromModelOutput([1, EmbeddingExpression.Dimensions], output);

        Assert.That(vector, Is.EqualTo(EmbeddingVector.Normalize(output)));
    }
}
