namespace SilentWave.Obj2Gltf
{
    /// <summary>
    /// A point that is subtracted from every vertex position before it is stored as a 32-bit float,
    /// in the axes of the OBJ file. A glTF file keeps positions as floats, which hold about 7 digits:
    /// a projected coordinate such as 8179735.03 would step by 0.5. The converter writes the origin
    /// back as the translation of each node, which a renderer can add in doubles.
    /// </summary>
    public readonly record struct PositionOrigin(double X, double Y, double Z)
    {
        /// <summary>
        /// True when no axis is moved: positions are then read exactly as they are in the file.
        /// </summary>
        public bool IsZero => X == 0 && Y == 0 && Z == 0;
    }
}
