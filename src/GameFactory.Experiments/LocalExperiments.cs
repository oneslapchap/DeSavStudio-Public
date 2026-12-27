using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GameFactory.Analytics;

namespace GameFactory.Experiments;

public enum ExperimentState { Stopped, Running, RolledBack }
public enum ExperimentVariant { Control, Treatment }
public enum ExperimentReportStatus { InsufficientSamples, ReadyForReview }

public sealed record ExperimentDefinition(string Id, string Hypothesis, string PrimaryMetric, int MinimumPerVariant);
public sealed record ExperimentAssignment(ExperimentVariant Variant, bool Enrolled);
public sealed record ExperimentObservation(string ParticipantId, bool PrimaryMetricReached, DataSource Source);
public sealed record ExperimentCohort(int Participants, int ReachedMetric)
{
    public decimal? Rate => Participants == 0 ? null : (decimal)ReachedMetric / Participants;
}

public sealed record ExperimentReport(
    ExperimentCohort Control, ExperimentCohort Treatment, ExperimentReportStatus Status);

public static class LocalExperiment
{
    public static ExperimentAssignment Assign(
        ExperimentDefinition definition, string participantId, ExperimentState state, bool optedIn)
    {
        Validate(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        return state == ExperimentState.Running && optedIn
            ? new ExperimentAssignment(Bucket(definition.Id, participantId), true)
            : new ExperimentAssignment(ExperimentVariant.Control, false);
    }

    public static ExperimentReport Summarize(
        ExperimentDefinition definition, IEnumerable<ExperimentObservation> observations)
    {
        Validate(definition);
        var distinct = new Dictionary<string, ExperimentObservation>(StringComparer.Ordinal);
        foreach (var observation in observations)
        {
            if (observation.Source != DataSource.SyntheticPlayerFixture)
                throw new ArgumentException("Local experiment reports accept only synthetic player fixtures.", nameof(observations));
            ArgumentException.ThrowIfNullOrWhiteSpace(observation.ParticipantId);
            if (!distinct.TryAdd(observation.ParticipantId, observation) && distinct[observation.ParticipantId] != observation)
                throw new ArgumentException("Conflicting outcomes share a participant ID.", nameof(observations));
        }

        int controlCount = 0, controlSuccesses = 0, treatmentCount = 0, treatmentSuccesses = 0;
        foreach (var observation in distinct.Values)
        {
            if (Bucket(definition.Id, observation.ParticipantId) == ExperimentVariant.Control)
            {
                controlCount++;
                if (observation.PrimaryMetricReached)
                    controlSuccesses++;
            }
            else
            {
                treatmentCount++;
                if (observation.PrimaryMetricReached)
                    treatmentSuccesses++;
            }
        }

        var status = controlCount >= definition.MinimumPerVariant && treatmentCount >= definition.MinimumPerVariant
            ? ExperimentReportStatus.ReadyForReview
            : ExperimentReportStatus.InsufficientSamples;
        return new ExperimentReport(new(controlCount, controlSuccesses), new(treatmentCount, treatmentSuccesses), status);
    }

    private static ExperimentVariant Bucket(string experimentId, string participantId)
    {
        var length = experimentId.Length.ToString(CultureInfo.InvariantCulture);
        var bytes = Encoding.UTF8.GetBytes($"{length}:{experimentId}{participantId}");
        var hash = SHA256.HashData(bytes);
        return (hash[0] & 1) == 0 ? ExperimentVariant.Control : ExperimentVariant.Treatment;
    }

    private static void Validate(ExperimentDefinition definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Hypothesis);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.PrimaryMetric);
        ArgumentOutOfRangeException.ThrowIfLessThan(definition.MinimumPerVariant, 1);
    }
}
