using Backend.Services.Embeddings;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// pins the normalisation of vectors computed in .NET
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class EmbeddingVectorTests {

    [Test, Parallelizable]
    [Description("A vector is scaled to length one without changing its direction.")]
    public void Normalize_ThreeFourFive_ScalesToLengthOneKeepingDirection() {
        float[] normalized = EmbeddingVector.Normalize([3f, 4f, 0f]);

        Assert.That(normalized, Is.EqualTo(new[] { 0.6f, 0.8f, 0f }).Within(1e-6));
    }


    [Test, Parallelizable]
    [Description("The input vector is left as it was.")]
    public void Normalize_Vector_DoesNotChangeInput() {
        float[] input = [3f, 4f];

        EmbeddingVector.Normalize(input);

        Assert.That(input, Is.EqualTo(new[] { 3f, 4f }));
    }


    [Test, Parallelizable]
    [Description("A vector of length one is not scaled again.")]
    public void Normalize_UnitVector_StaysUnchanged() {
        float[] unit = EmbeddingVector.Normalize([0.6f, 0.8f]);

        Assert.That(EmbeddingVector.Normalize(unit), Is.EqualTo(unit).Within(1e-6));
    }


    [Test, Parallelizable]
    [Description("The length is summed in double precision, so 768 large components do not overflow float.")]
    public void Normalize_LargeComponents_ProducesFiniteUnitVector() {
        float[] large = Enumerable.Repeat(1e20f, EmbeddingExpression.Dimensions).ToArray();

        float[] normalized = EmbeddingVector.Normalize(large);

        Assert.That(normalized.Sum(component => (double) component * component), Is.EqualTo(1.0).Within(1e-5));
    }


    [Test, Parallelizable]
    [Description("A component which is not finite is refused instead of being stored.")]
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    public void Normalize_ComponentNotFinite_Throws(float component) {
        Assert.Throws<InvalidOperationException>(() => EmbeddingVector.Normalize([1f, component]));
    }


    [Test, Parallelizable]
    [Description("A vector without length can not be scaled and is refused.")]
    public void Normalize_ZeroVector_Throws() {
        Assert.Throws<InvalidOperationException>(() => EmbeddingVector.Normalize([0f, 0f]));
    }
}
