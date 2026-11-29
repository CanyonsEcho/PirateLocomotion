namespace GorillaLocomotion
{
    using UnityEngine;

    public class Surface : MonoBehaviour
    {
        [Range(0f, 1f)]
        public float slipPercentage;
        public string materialName;
    }
}
