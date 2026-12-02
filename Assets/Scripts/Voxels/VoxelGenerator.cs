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
	ComputeBuffer heightBuffer;
	ComputeBuffer voxelBufferR;
	ComputeBuffer voxelBufferW;
	ComputeBuffer soilBuffer;
	ComputeBuffer randomBuffer;

	private float[,,] noiseArray1;
	private float[,,] noiseArray2;
	private float[,,] erosionArray;
	private int[,,] voxelArray;

	private float[,,] noiseSand;
	private float[,,] noiseSilt;
	private float[,,] noiseClay;

	private float[,,] noiseCaves;
	private bool[,,] exposedToSky;
	private int[,,] randomInts;


	[SerializeField]
	private Vector3Int worldSize = new Vector3Int(512, 64, 512);
	private Vector3Int areaSize;
	private Vector3Int areaOrigin;// = Vector3Int.zero;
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



	// ** Generate
	public void Generate(Vector3Int worldSize, Vector3Int areaSize, Vector3Int areaOrigin)
	{
		this.worldSize = worldSize;
		this.areaSize = areaSize;// + 4 * Vector3Int.one; // add 2 voxel buffer on each side
		this.areaOrigin = areaOrigin;// - 2 * Vector3Int.one; // add 2 voxel buffer on each side

		soilNorm = SoilWeight.normalized;

		voxels = new Voxel[this.worldSize.x, this.worldSize.y, this.worldSize.z];

		UnityEngine.Random.InitState(Seed);
		int seed = GetNextSeed(Seed);

		int bufferSize = worldSize.x * worldSize.y * worldSize.z;
		int sf = sizeof(float);
		int si = sizeof(int);
		int[] voxelArray1d = new int[bufferSize];
		voxelArray = new int[this.worldSize.x, this.worldSize.y, this.worldSize.z];
		int[] randomArray1d = new int[bufferSize];
		randomInts = new int[worldSize.x, worldSize.y, worldSize.z];

		buffers = new Dictionary<string, ComputeBuffer>
		{
			{ "NoiseBuffer",    new ComputeBuffer(bufferSize, sf) },
			{ "SoilBuffer",     new ComputeBuffer(bufferSize, sf*3) },
			{ "VoxelBufferW",   new ComputeBuffer(bufferSize, si) },
			{ "VoxelBufferR",   new ComputeBuffer(bufferSize, si) },
			{ "RandomBuffer",   new ComputeBuffer(bufferSize, si) }
		};


		// heightBuffer = new ComputeBuffer(bufferSize, sizeof(float));
		// voxelBufferR = new ComputeBuffer(bufferSize, sizeof(int));
		// voxelBufferW = new ComputeBuffer(bufferSize, sizeof(int));
		// soilBuffer = new ComputeBuffer(bufferSize, 3 * sizeof(float));
		// randomBuffer = new ComputeBuffer(bufferSize, sizeof(int));

		ComputePass(seed, "InitialHeight");
		ComputePass(seed, "SetStone");
		ComputePass(seed, "ErodeSurface");
		// ComputePass(seed, "AddSoilLayer");
		// ComputePass(seed, "AddWater");
		ComputePass(seed, "RandomInt");
		//GenerateNoiseGPU(0.2f * Vector3.one, seed, Octaves, "AddTrees");


		buffers["VoxelBufferR"].GetData(voxelArray1d);
		buffers["RandomBuffer"].GetData(randomArray1d);
		// voxelBufferR.GetData(voxelArray1d);
		// randomBuffer.GetData(randomArray1d);

		for (int x = 0; x < worldSize.x; x++)
			for (int z = 0; z < worldSize.z; z++)
				for (int y = 0; y < worldSize.y; y++)
				{
					voxelArray[x, y, z] = voxelArray1d[x + worldSize.x * y + worldSize.x * worldSize.y * z];
					randomInts[x, y, z] = randomArray1d[x + worldSize.x * y + worldSize.x * worldSize.y * z];
				}

		seed = GetNextSeed(seed);
		// GenerateNoiseGPU(out noiseArray2, 0.2f * Vector3.one, seed, Octaves);
		// seed = GetNextSeed(seed);
		//ErosionGPU();

		//LoopXZ(BuildTerrain);
		LoopXYZ(BuildTerrain);

		// exposedToSky = new bool[this.worldSize.x, this.worldSize.y, this.worldSize.z];
		// LoopXZ(CheckSkyExposure);

		//LoopXYZ(AddGrass);

		// heightBuffer.Release();
		// voxelBufferR.Release();
		foreach (KeyValuePair<string, ComputeBuffer> b in buffers)
		{
			b.Value.Release();
		}
	}


	public Voxel[,,] GetGeneratedVoxels()
	{
		return voxels;
	}
	public Voxel[,,] GetGeneratedVoxels(int margin)
	{
		int3 croppedSize = new int3(worldSize.x - 2 * margin, worldSize.y - 2 * margin, worldSize.z - 2 * margin);
		//Debug.Log($"world size: {worldSize}, croppedSize: {croppedSize}");
		Voxel[,,] result = new Voxel[croppedSize.x, croppedSize.y, croppedSize.z];
		for (int x = 0; x < croppedSize.x; x++)
		{
			for (int y = 0; y < croppedSize.y; y++)
			{
				for (int z = 0; z < croppedSize.z; z++)
				{
					result[x, y, z] = voxels[x + margin, y + margin, z + margin];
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
		if (x < worldSize.x && y < worldSize.y && z < worldSize.z && x >= 0 && y >= 0 && z >= 0)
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
		if (x < worldSize.x && y < worldSize.y && z < worldSize.z && x >= 0 && y >= 0 && z >= 0)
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
		Vector3Int Size3D = new Vector3Int(worldSize.x, worldSize.y, worldSize.z);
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
		Vector2Int Size2D = new Vector2Int(worldSize.x, worldSize.z);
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
		// NoiseCS.SetBuffer(kernelID, "NoiseBuffer", heightBuffer);
		// NoiseCS.SetBuffer(kernelID, "SoilBuffer", soilBuffer);
		// NoiseCS.SetBuffer(kernelID, "VoxelBufferW", voxelBufferW);
		// NoiseCS.SetBuffer(kernelID, "VoxelBufferR", voxelBufferR);
		// NoiseCS.SetBuffer(kernelID, "RandomBuffer", randomBuffer);

		// settings
		int[] size = new int[3] { worldSize.x, worldSize.y, worldSize.z };
		int[] origin = new int[3] { areaOrigin.x, areaOrigin.y, areaOrigin.z };
		int[] threads = new int[3] { Threads.x, Threads.y, Threads.z };
		int[] threadSize = new int[3] { size[0] / threads[0], size[1] / threads[1], size[2] / threads[2] };
		int[] threadGroups = new int[3] { ThreadGroups.x, ThreadGroups.y, ThreadGroups.z };

		NoiseCS.SetInts("WorldSize", size);
		NoiseCS.SetInts("WorldOrigin", origin);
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
		NoiseCS.Dispatch(kernelID, ThreadGroups.x, ThreadGroups.y, ThreadGroups.z);// threads[0], threads[1], threads[2]);

		buffers["VoxelBufferR"] = buffers["VoxelBufferW"];
		//voxelBufferR = voxelBufferW;


	}



	private void BuildTerrain(int x, int y, int z)
	{
		Voxel v = new Voxel(voxelArray[x, y, z]);
		v.Random = randomInts[x, y, z];
		SetVoxel(x, y, z, v);

	}
	private void AddGrass(int x, int y, int z)
	{
		Voxel v = GetVoxel(x, y, z);
		if (!v.IsEmpty() && GetVoxel(x, y + 1, z).IsEmpty())
		{
			v.Grassy = true;
			SetVoxel(x, y, z, v);
		}
		// if (exposedToSky[x, y, z])
		// {
		// 	Voxel v = GetVoxel(x, y, z);
		// 	v.Grassy = true;
		// 	SetVoxel(x, y, z, v);
		// }
	}



	#endregion

}
