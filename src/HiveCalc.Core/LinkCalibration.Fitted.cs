namespace HiveCalc.Core;

// Relative Link settings from fit08. Shared trip calibration from research/model20.
public readonly partial record struct LinkCalibration
{
    public static readonly LinkCalibration[] Fitted =
    [
        new(0, 0.1222, 0.1849, 3.41 * HoneyModel.TripCalibration),
        new(0.1, 0.1133, 0.1849, 3.411 * HoneyModel.TripCalibration),
        new(0.25, 0.1015, 0.1849, 3.412 * HoneyModel.TripCalibration),
        new(0.5, 0.0855, 0.1849, 3.413 * HoneyModel.TripCalibration),
        new(1, 0.0633, 0.1849, 3.415 * HoneyModel.TripCalibration),
    ];
}
