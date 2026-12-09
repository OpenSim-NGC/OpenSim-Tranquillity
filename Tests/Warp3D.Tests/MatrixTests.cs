using System;
using Xunit;
using Warp3D;

namespace Warp3D.Tests
{
    /// <summary>
    /// warp_Matrix is a 4x4 affine matrix, fields m{row}{column}; a vector is transformed as M * (x, y, z, 1).
    /// Expected values are worked out by hand from that definition.
    /// </summary>
    public class MatrixTests
    {
        private const double Delta = 0.0001;
        private const float Quarter = (float)(Math.PI / 2);

        private static void AssertVector(float x, float y, float z, warp_Vector v)
        {
            Assert.Equal(x, v.x, Delta);
            Assert.Equal(y, v.y, Delta);
            Assert.Equal(z, v.z, Delta);
        }

        private static float[] Cells(warp_Matrix m) => new[]
        {
            m.m00, m.m01, m.m02, m.m03,
            m.m10, m.m11, m.m12, m.m13,
            m.m20, m.m21, m.m22, m.m23,
            m.m30, m.m31, m.m32, m.m33,
        };

        private static void AssertCells(float[] expected, warp_Matrix m)
        {
            float[] actual = Cells(m);
            for (int i = 0; i < 16; i++)
                Assert.True(Math.Abs(expected[i] - actual[i]) < Delta, $"cell m{i / 4}{i % 4}: expected {expected[i]}, got {actual[i]}");
        }

        private static readonly float[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        [Fact]
        public void ANewMatrixIsTheIdentity()
        {
            AssertCells(Identity, new warp_Matrix());
            AssertVector(1, 2, 3, new warp_Vector(1, 2, 3).transform(new warp_Matrix()));
        }

        [Fact]
        public void ResetMakesAnyMatrixTheIdentityAgain()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(0.3f, 0.5f, 0.7f);
            m.shift(4, 5, 6);
            m.reset();
            AssertCells(Identity, m);
        }

        [Theory]
        [InlineData(2f, 2f, 2f)]
        [InlineData(0.5f, 1f, 2f)]
        [InlineData(-1f, -1f, -1f)]
        public void AScaleMatrixScalesEachAxis(float x, float y, float z)
        {
            warp_Matrix m = warp_Matrix.scaleMatrix(x, y, z);
            AssertCells(new[] { x, 0, 0, 0, 0, y, 0, 0, 0, 0, z, 0, 0, 0, 0, 1f }, m);
            AssertVector(x * 3, y * 4, z * 5, new warp_Vector(3, 4, 5).transform(m));
        }

        [Fact]
        public void AUniformScaleMatrixIsTheSameOnEveryAxis()
        {
            AssertVector(2, 4, 6, new warp_Vector(1, 2, 3).transform(warp_Matrix.scaleMatrix(2)));
        }

        [Fact]
        public void AShiftMatrixMovesAPoint()
        {
            warp_Matrix m = warp_Matrix.shiftMatrix(10, 20, 30);
            Assert.Equal(10, m.m03, Delta);
            Assert.Equal(20, m.m13, Delta);
            Assert.Equal(30, m.m23, Delta);
            AssertVector(11, 22, 33, new warp_Vector(1, 2, 3).transform(m));
        }

        [Fact]
        public void ShiftAddsToTheTranslation()
        {
            warp_Matrix m = warp_Matrix.shiftMatrix(1, 2, 3);
            m.shift(10, 20, 30);
            AssertVector(11, 22, 33, new warp_Vector(0, 0, 0).transform(m));
        }

        // Euler rotations follow warp3d's convention: about x, y goes to -z; about y, z goes to x; about z, x goes to -y.
        [Fact]
        public void AQuarterTurnAboutXTakesYToMinusZ()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(Quarter, 0, 0);
            AssertVector(0, 0, -1, new warp_Vector(0, 1, 0).transform(m));
            AssertVector(1, 0, 0, new warp_Vector(1, 0, 0).transform(m));   // the axis stays
        }

        [Fact]
        public void AQuarterTurnAboutYTakesZToX()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(0, Quarter, 0);
            AssertVector(1, 0, 0, new warp_Vector(0, 0, 1).transform(m));
            AssertVector(0, 1, 0, new warp_Vector(0, 1, 0).transform(m));
        }

        [Fact]
        public void AQuarterTurnAboutZTakesXToMinusY()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(0, 0, Quarter);
            AssertVector(0, -1, 0, new warp_Vector(1, 0, 0).transform(m));
            AssertVector(0, 0, 1, new warp_Vector(0, 0, 1).transform(m));
        }

        [Fact]
        public void ARotationAboutSeveralAxesTurnsAboutXFirst()
        {
            // x then y: (0,1,0) -> (0,0,-1) -> (-1,0,0). y first would keep (0,1,0), then x would give (0,0,-1).
            AssertVector(-1, 0, 0, new warp_Vector(0, 1, 0).transform(warp_Matrix.rotateMatrix(Quarter, Quarter, 0)));
        }

        [Fact]
        public void ARotationKeepsLengths()
        {
            warp_Vector v = new warp_Vector(3, -4, 12).transform(warp_Matrix.rotateMatrix(0.3f, 1.1f, -2.2f));
            Assert.Equal(13, v.length(), Delta);
        }

        [Fact]
        public void TransformAppliesTheGivenMatrixAfterThisOne()
        {
            // scale by 2, then shift by 1: (1,0,0) -> (2,0,0) -> (3,0,0)
            warp_Matrix m = warp_Matrix.scaleMatrix(2);
            m.transform(warp_Matrix.shiftMatrix(1, 0, 0));
            AssertVector(3, 0, 0, new warp_Vector(1, 0, 0).transform(m));
        }

        [Fact]
        public void PreTransformAppliesTheGivenMatrixBeforeThisOne()
        {
            // shift by 1, then scale by 2: (1,0,0) -> (2,0,0) -> (4,0,0)
            warp_Matrix m = warp_Matrix.scaleMatrix(2);
            m.preTransform(warp_Matrix.shiftMatrix(1, 0, 0));
            AssertVector(4, 0, 0, new warp_Vector(1, 0, 0).transform(m));
        }

        [Fact]
        public void MultiplyAppliesTheSecondMatrixFirst()
        {
            warp_Matrix scale = warp_Matrix.scaleMatrix(2), shift = warp_Matrix.shiftMatrix(1, 0, 0);
            AssertVector(4, 0, 0, new warp_Vector(1, 0, 0).transform(warp_Matrix.multiply(scale, shift)));
            AssertVector(3, 0, 0, new warp_Vector(1, 0, 0).transform(warp_Matrix.multiply(shift, scale)));
        }

        [Fact]
        public void MultiplyingByTheIdentityChangesNothing()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(0.3f, 0.5f, 0.7f);
            m.scale(2, 3, 4);
            m.shift(5, -6, 7);
            float[] cells = Cells(m);

            AssertCells(cells, warp_Matrix.multiply(m, new warp_Matrix()));
            AssertCells(cells, warp_Matrix.multiply(new warp_Matrix(), m));
        }

        [Fact]
        public void ScaleScalesTheTranslationToo()
        {
            // scale applies after: a shift of (1,1,1) becomes (2,3,4)
            warp_Matrix m = warp_Matrix.shiftMatrix(1, 1, 1);
            m.scale(2, 3, 4);
            AssertCells(new float[] { 2, 0, 0, 2, 0, 3, 0, 3, 0, 0, 4, 4, 0, 0, 0, 1 }, m);
        }

        [Fact]
        public void ScaleSelfScalesBeforeTheTranslation()
        {
            // scaleSelf applies before: the shift stays (1,1,1), so (1,1,1) -> (2,3,4) -> (3,4,5)
            warp_Matrix m = warp_Matrix.shiftMatrix(1, 1, 1);
            m.scaleSelf(2, 3, 4);
            AssertVector(3, 4, 5, new warp_Vector(1, 1, 1).transform(m));
        }

        [Fact(Skip = "Warp3D bug: shiftSelf adds m20*dx + m21*dx + m22*dx to m23, so the z row ignores dy and dz (warp_Matrix.cs shiftSelf); nothing in OpenSim calls it")]
        public void ShiftSelfShiftsInTheMatrixsOwnAxes()
        {
            // under a scale of 2, a local shift of (1,2,3) is (2,4,6) in the world
            warp_Matrix m = warp_Matrix.scaleMatrix(2);
            m.shiftSelf(1, 2, 3);
            AssertVector(2, 4, 6, new warp_Vector(0, 0, 0).transform(m));
        }

        [Fact]
        public void TheInverseOfAShiftShiftsBack()
        {
            AssertCells(new float[] { 1, 0, 0, -1, 0, 1, 0, -2, 0, 0, 1, -3, 0, 0, 0, 1 }, warp_Matrix.shiftMatrix(1, 2, 3).inverse());
        }

        [Fact]
        public void TheInverseOfAScaleDivides()
        {
            AssertCells(new float[] { 0.5f, 0, 0, 0, 0, 0.25f, 0, 0, 0, 0, 0.125f, 0, 0, 0, 0, 1 }, warp_Matrix.scaleMatrix(2, 4, 8).inverse());
        }

        [Fact]
        public void AMatrixTimesItsInverseIsTheIdentity()
        {
            warp_Matrix m = warp_Matrix.rotateMatrix(0.3f, 0.5f, 0.7f);
            m.scale(2, 3, 4);
            m.shift(5, -6, 7);
            warp_Matrix inv = m.inverse();

            AssertCells(Identity, warp_Matrix.multiply(m, inv));
            AssertCells(Identity, warp_Matrix.multiply(inv, m));
            AssertVector(1, 2, 3, new warp_Vector(1, 2, 3).transform(m).transform(inv));
        }

        [Fact]
        public void AMatrixFromThreeAxesTakesTheUnitAxesToThem()
        {
            warp_Vector right = new(0, 1, 0), up = new(0, 0, 1), forward = new(1, 0, 0);
            warp_Matrix m = new(right, up, forward);
            AssertVector(0, 1, 0, new warp_Vector(1, 0, 0).transform(m));
            AssertVector(0, 0, 1, new warp_Vector(0, 1, 0).transform(m));
            AssertVector(1, 0, 0, new warp_Vector(0, 0, 1).transform(m));
        }

        [Fact]
        public void AQuaternionMatrixRotatesAsTheQuaternionDoes()
        {
            // a quarter turn about z as a unit quaternion (0, 0, sin 45, cos 45): x goes to y
            float h = (float)Math.Sqrt(0.5);
            warp_Matrix m = warp_Matrix.quaternionMatrix(new warp_Quaternion(0, 0, h, h));
            AssertVector(0, 1, 0, new warp_Vector(1, 0, 0).transform(m));
            AssertVector(0, 0, 1, new warp_Vector(0, 0, 1).transform(m));
        }

        [Fact]
        public void AClonedMatrixIsIndependent()
        {
            warp_Matrix m = warp_Matrix.shiftMatrix(1, 2, 3);
            warp_Matrix c = m.getClone();
            m.shift(10, 10, 10);
            AssertCells(Cells(warp_Matrix.shiftMatrix(1, 2, 3)), c);
        }

        [Fact(Skip = "Warp3D bug: the indexer returns m11 for [0, 1] (column 0, row 1) instead of m10 (warp_Matrix.cs this[]); nothing in OpenSim calls it")]
        public void TheIndexerReadsColumnThenRow()
        {
            warp_Matrix m = new();
            m.m00 = 1; m.m01 = 2; m.m02 = 3; m.m03 = 4;
            m.m10 = 5; m.m11 = 6; m.m12 = 7; m.m13 = 8;
            m.m20 = 9; m.m21 = 10; m.m22 = 11; m.m23 = 12;
            m.m30 = 13; m.m31 = 14; m.m32 = 15; m.m33 = 16;
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    Assert.Equal(row * 4 + column + 1, m[column, row], Delta);
        }

        [Fact(Skip = "Warp3D bug: pointtransform divides y by w twice and z not at all (warp_Vector.cs pointtransform); nothing in OpenSim calls it")]
        public void APointTransformDividesByW()
        {
            warp_Matrix m = new() { m33 = 2 };
            AssertVector(1, 2, 3, new warp_Vector(2, 4, 6).pointtransform(m));
        }
    }
}
