using System.Collections;
using UnityEngine;

public class InitializationQueue : MonoBehaviour
{
    public VoxelWorld world;
    public Registry registry;
    public PlayerController playerController;

    public IEnumerator delayedInitialization;
    public float Delay = 3f;

    void Awake()
    {
        Initialize();
    }

    void Initialize()
    {
        registry.Initialize();
        world.Initialize();

        delayedInitialization = InitializeDelayed();
        StartCoroutine(delayedInitialization);

    }

    private IEnumerator InitializeDelayed()
    {
        yield return new WaitForSeconds(Delay);
        playerController.Initialize();
    }
}
