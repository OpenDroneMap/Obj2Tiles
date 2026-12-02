using System;
using System.Text;

namespace SilentWave.Obj2Gltf
{
    public class GltfConverterOptions
    {
        /// <summary>
        /// obj and mtl files' text encoding
        /// </summary>
        public Encoding ObjEncoding { get; set; }

        /// <summary>
        /// Default is false
        /// </summary>
        public bool RemoveDegenerateFaces { get; set; } = false;

        /// <summary>
        /// Default is false
        /// </summary>
        public bool DeleteOriginals { get; set; } = false;

        /// <summary>
        /// Marks every output material with the KHR_materials_unlit extension, so viewers render
        /// the base color texture as-is without applying PBR lighting. Useful for photogrammetry
        /// content where lighting is already baked into the textures. Default is false.
        /// </summary>
        public bool UnlitMaterials { get; set; } = false;

        /// <summary>
        /// When true, every referenced raster texture is re-encoded to KTX2 (Basis Universal) and the
        /// textures are rewritten to use the KHR_texture_basisu extension. Requires the libktx native
        /// library to be resolvable (see <see cref="KtxToolPath"/>).
        /// </summary>
        public bool EncodeKtx2 { get; set; } = false;

        /// <summary>
        /// When true, use UASTC (higher quality, larger) instead of the default ETC1S/BasisLZ mode.
        /// </summary>
        public bool Ktx2Uastc { get; set; } = false;

        /// <summary>
        /// ETC1S/BasisLZ quality level [1,255] (higher = better quality/larger). Default 128.
        /// When <see cref="Ktx2Uastc"/> is set this is reinterpreted as the UASTC quality level [0,4].
        /// </summary>
        public int Ktx2QualityLevel { get; set; } = 128;

        /// <summary>
        /// ETC1S/BasisLZ compression level [0,6] (speed vs. quality). Default 1.
        /// </summary>
        public int Ktx2CompressionLevel { get; set; } = 1;

        /// <summary>
        /// Number of encoder threads per KTX2 texture. 0 preserves the current single-threaded default.
        /// </summary>
        public int Ktx2Threads { get; set; } = 0;

        /// <summary>
        /// Zstandard supercompression level [1,22] for UASTC KTX2 textures. 0 disables it.
        /// </summary>
        public int Ktx2ZstdLevel { get; set; } = 0;

        /// <summary>
        /// Optional path to the native KTX-Software library (libktx: ktx.dll / libktx.so / libktx.dylib)
        /// or the directory containing it, used for KTX2 encoding via P/Invoke. When null the library is
        /// resolved from the OBJ2TILES_KTX environment variable, next to the executable, or on the
        /// system library path.
        /// </summary>
        public string KtxToolPath { get; set; } = null;

        /// <summary>
        /// Point subtracted from every vertex position before it is stored as a 32-bit float, and written
        /// as the translation of each node that has a mesh, so a model with large coordinates (a projected
        /// coordinate system) keeps its precision. The default is zero: positions are read as they are and
        /// the nodes have no translation. Use <see cref="WithPositionOrigin"/> to set it on a copy.
        /// </summary>
        public PositionOrigin PositionOrigin { get; set; }

        /// <summary>
        /// A copy of these options with the given position origin. Every other option is kept, and the
        /// instance that is copied is not changed, because it can be shared by conversions that run in parallel.
        /// </summary>
        public GltfConverterOptions WithPositionOrigin(PositionOrigin origin)
        {
            var copy = (GltfConverterOptions)MemberwiseClone();
            copy.PositionOrigin = origin;
            return copy;
        }
    }
}
