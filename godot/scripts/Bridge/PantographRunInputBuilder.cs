namespace Pixapillars.Bridge;

public static class PantographRunInputBuilder
{
    public static IReadOnlyList<PantographRunInput> Build(
        PantographBridgeOptions options,
        PantographRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(request);

        var inputs = new List<PantographRunInput>
        {
            new(options.PromptNodeId, options.PromptPortId, request.Prompt),
        };

        AddNumberInput(inputs, options.WidthNodeId, options.DimensionPortId, options.ImageWidth);
        AddNumberInput(inputs, options.HeightNodeId, options.DimensionPortId, options.ImageHeight);
        AddNumberInput(inputs, options.SeedNodeId, options.SeedPortId, request.Seed);

        return inputs;
    }

    private static void AddNumberInput(
        List<PantographRunInput> inputs,
        string? nodeId,
        string portId,
        int value)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(portId))
        {
            return;
        }

        inputs.Add(new PantographRunInput(nodeId, portId, value));
    }
}
