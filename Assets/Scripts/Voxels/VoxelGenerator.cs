using Sirenix.OdinInspector;
using Sirenix.Utilities;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Collections;
using Unity.Mathematics;

//using Unity.Mathematics;
using UnityEditor;
using UnityEditor.AdaptivePerformance.Editor;
using UnityEngine;


public class VoxelGenerator : MonoBehaviour
{
	public ComputeShader NoiseCS;
	public int3 ThreadGroups = new int3(16, 1, 16);
	public int3 Threads = new int3(1, 16, 1);
	//private RenderTexture noiseRT;
	//private ComputeBuffer noiseBuffer1;
	//private ComputeBuffer erosionBuffer;
	//private ComputeBuffer noiseBuffer2;
	private int[,,] voxelArray;
	private int[,,] randomInts;


	[SerializeField]
	private Vector3Int AreaSize = new Vector3Int(512, 64, 512);
	private Vector3Int WorldSize;
	private Vector3Int AreaOrigin;// = Vector3Int.zero;
	private WorldGenSettings worldSettings;
	private Voxel[,,] voxels;

	public float Scale = 0.02f;
	public float HeightRange = 10f;
	public float HeightOffset = 40f;
	public int Octaves = 3;
	public float OctaveStrength = 0.3f;
	public float OctaveScale = 1.5f;

	public int Seed = 1;

	public AnimationCurve CaveHeightCurve;
	public float CaveThreshold = 0.3f;
	public float CaveWidth = 0.08f;
	public bool InvertCaves;

	public bool DoStoneLayers = false;
	public Vector3 SoilWeight = new Vector3(1f, 1f, 1f);
	private Vector3 soilNorm;

	private Dictionary<string, ComputeBuffer> buffers;

	const int MARGIN = 16;

	// ** Generate
	public void Generate(Vector3Int world, Vector3Int area, Vector3Int origin)
	{
		WorldSize = world;
		AreaSize = area + 2 * MARGIN * Vector3Int.one; // add 2 voxel buffer on each side
		AreaOrigin = origin - MARGIN * Vector3Int.one; // add 2 voxel buffer on each side

		soilNorm = SoilWeight.normalized;

		voxels = new Voxel[AreaSize.x, AreaSize.y, AreaSize.z];

		UnityEngine.Random.InitState(Seed);
		int seed = GetNextSeed(Seed);
		seed = VoxelWorld.Instance.WorldSeed;

		int bufferSize = AreaSize.x * AreaSize.y * AreaSize.z;
		int sf = sizeof(float);
		int si = sizeof(int);
		int[] voxelArray1d = new int[bufferSize];
		voxelArray = new int[AreaSize.x, AreaSize.y, AreaSize.z];
		int[] randomArray1d = new int[bufferSize];
		randomInts = new int[AreaSize.x, AreaSize.y, AreaSize.z];

		buffers = new Dictionary<string, ComputeBuffer>
		{
			{ "NoiseBuffer",    new ComputeBuffer(bufferSize, sf) },
			{ "SoilBuffer",     new ComputeBuffer(bufferSize, sf*3) },
			{ "VoxelBufferW",   new ComputeBuffer(bufferSize, si) },
			{ "VoxelBufferR",   new ComputeBuffer(bufferSize, si) },
			{ "RandomBuffer",   new ComputeBuffer(bufferSize, si) }
		};

		ComputePass(seed, "InitialHeight");
		ComputePass(seed, "SetStone");
		ComputePass(seed + 1, "ErodeSurface");
		ComputePass(seed, "AddSoilLayer");
		// ComputePass(seed, "AddWater");
		ComputePass(seed, "RandomInt");


		buffers["VoxelBufferR"].GetData(voxelArray1d);
		buffers["RandomBuffer"].GetData(randomArray1d);

		for (int x = 0; x < AreaSize.x; x++)
			for (int z = 0; z < AreaSize.z; z++)
				for (int y = 0; y < AreaSize.y; y++)
				{
					voxelArray[x, y, z] = voxelArray1d[x + AreaSize.x * y + AreaSize.x * AreaSize.y * z];
					randomInts[x, y, z] = randomArray1d[x + AreaSize.x * y + AreaSize.x * AreaSize.y * z];
				}

		seed = GetNextSeed(seed);


		//LoopXYZ(BuildTerrain);


		foreach (KeyValuePair<string, ComputeBuffer> b in buffers)
		{
			b.Value.Release();
		}
	}


	public Voxel[,,] GetGeneratedVoxels()
	{
		Vector3Int croppedSize = AreaSize - 2 * MARGIN * Vector3Int.one;
		//Debug.Log($"world size: {worldSize}, croppedSize: {croppedSize}");
		Voxel[,,] result = new Voxel[croppedSize.x, croppedSize.y, croppedSize.z];
		for (int x = 0; x < croppedSize.x; x++)
		{
			for (int y = 0; y < croppedSize.y; y++)
			{
				for (int z = 0; z < croppedSize.z; z++)
				{
					Voxel v = new Voxel(voxelArray[x + MARGIN, y + MARGIN, z + MARGIN]);
					v.Random = randomInts[x + MARGIN, y + MARGIN, z + MARGIN];
					result[x, y, z] = v;
				}
			}
		}
		return result;
	}


	int GetNextSeed(int seed)
	{
		UnityEngine.Random.InitState(seed);
		int newSeed = Mathf.FloorToInt(UnityEngine.Random.Range(0, 999999));
		//Debug.Log($"seed:{newSeed}");
		return newSeed;
	}

	#region GET/SET
	private bool SetVoxel(int x, int y, int z, Voxel voxel)
	{
		if (x < AreaSize.x && y < AreaSize.y && z < AreaSize.z && x >= 0 && y >= 0 && z >= 0)
		{
			voxels[x, y, z] = voxel;
			return true;
		}
		else
		{
			return false;
		}
	}
	private Voxel GetVoxel(int x, int y, int z)
	{
		if (x < AreaSize.x && y < AreaSize.y && z < AreaSize.z && x >= 0 && y >= 0 && z >= 0)
		{
			return voxels[x, y, z];
		}
		else
		{
			return new Voxel(-1);
		}
	}
	#endregion

	#region LOOPS
	private void LoopXYZ(Action<int, int, int> loopFunction)
	{
		Vector3Int Size3D = new Vector3Int(AreaSize.x, AreaSize.y, AreaSize.z);
		for (int x = 0; x < Size3D.x; x++)
		{
			for (int z = 0; z < Size3D.z; z++)
			{
				for (int y = 0; y < Size3D.y; y++)
				{
					loopFunction(x, y, z);
				}
			}
		}
	}
	private void LoopXZ(Action<int, int> loopFunction)
	{
		Vector2Int Size2D = new Vector2Int(AreaSize.x, AreaSize.z);
		for (int x = 0; x < Size2D.x; x++)
		{
			for (int z = 0; z < Size2D.y; z++)
			{
				loopFunction(x, z);
			}
		}
	}
	#endregion

	#region PASSES 

	private void ComputePass(int seed, string kernel)
	{
		int kernelID = NoiseCS.FindKernel(kernel);

		// buffers
		foreach (KeyValuePair<string, ComputeBuffer> b in buffers)
		{
			NoiseCS.SetBuffer(kernelID, b.Key, b.Value);
		}

		// settings
		int[] areaSize = new int[3] { AreaSize.x, AreaSize.y, AreaSize.z };
		int[] worldSize = new int[3] { WorldSize.x, WorldSize.y, WorldSize.z };
		int[] areaOrigin = new int[3] { AreaOrigin.x, AreaOrigin.y, AreaOrigin.z };
		int[] threads = new int[3] { Threads.x, Threads.y, Threads.z };
		int[] threadSize = new int[3] { areaSize[0] / threads[0], areaSize[1] / threads[1], areaSize[2] / threads[2] };
		int[] threadGroups = new int[3] { AreaSize.x, 1, AreaSize.z };

		NoiseCS.SetInts("AreaSize", areaSize);
		NoiseCS.SetInts("WorldSize", worldSize);
		NoiseCS.SetInts("AreaOrigin", areaOrigin);
		NoiseCS.SetInts("ThreadCount", threads);
		NoiseCS.SetInts("ThreadGroups", threadGroups);
		NoiseCS.SetInts("ThreadSize", threadSize);
		NoiseCS.SetInt("Seed", seed);
		NoiseCS.SetVector("Scale", Scale * Vector3.one);
		NoiseCS.SetInt("Octaves", Octaves);
		NoiseCS.SetFloat("OctaveScale", OctaveScale);
		NoiseCS.SetFloat("OctaveStrength", OctaveStrength);
		NoiseCS.SetFloat("CaveWidth", CaveWidth);


		// DISPATCH
		NoiseCS.Dispatch(kernelID, AreaSize.x, 1, AreaSize.z);// threads[0], threads[1], threads[2]);

		//(buffers["VoxelBufferR"], buffers["VoxelBufferW"]) = (buffers["VoxelBufferW"], buffers["VoxelBufferR"]);
		buffers["VoxelBufferR"] = buffers["VoxelBufferW"];
		//voxelBufferR = voxelBufferW;


	}



	private void BuildTerrain(int x, int y, int z)
	{
		Voxel v = new Voxel(voxelArray[x, y, z]);
		v.Random = randomInts[x, y, z];
		SetVoxel(x, y, z, v);

	}




	#endregion

}
