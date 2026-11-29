using System;

namespace LandingPoc
{
    internal struct GlideRateController
    {
        private GlideAxisControl pitch, roll, yaw;
        private GlideRateResponse response;

        internal AttitudeVector TargetRates => new AttitudeVector(pitch.TargetRate, roll.TargetRate, yaw.TargetRate);
        internal double UnsmoothedPitchTargetRate => pitch.UnsmoothedTargetRate;
        internal double PitchBrakingAuthority => pitch.BrakingAuthority;
        internal double RequestedPitchInput => pitch.RequestedInput;
        internal long PitchCrossings => pitch.Crossings;
        internal double RollRequest { get; private set; }
        internal double RollBudget { get; private set; }
        internal double RollPositionRate => roll.TargetRate;
        internal long RollCrossings => roll.Crossings;
        internal GlideRateResponse Response => response;

        internal AttitudeVector Update(AttitudeVector error, AttitudeVector rate, AttitudeVector applied,
            AttitudeVector positive, AttitudeVector negative, double step, bool reset, bool resetModel,
            bool manualPitch, bool manualRoll, bool manualYaw)
        {
            response.Observe(rate, applied, positive, negative, step,
                reset || resetModel || manualPitch || manualRoll || manualYaw);
            // Feed the learned full-input acceleration back into the braking
            // profile so the demanded rate is based on what the vessel actually
            // achieves rather than only on the nominal torque over inertia.
            double pitchTrust = GlideRateResponse.Component(response.Confidence, 0);
            double yawTrust = GlideRateResponse.Component(response.Confidence, 2);
            double rollTrust = GlideRateResponse.Component(response.Confidence, 1);
            double pitchResponse = GlideRateResponse.Component(response.EstimatedStrength, 0);
            double yawResponse = GlideRateResponse.Component(response.EstimatedStrength, 2);
            double rollResponse = GlideRateResponse.Component(response.EstimatedStrength, 1);
            double fallbackPitch = pitch.Update(error.X, rate.X, applied.X, positive.X, negative.X,
                step, AttitudeGuidance.CoastMaxRate, 1, reset || manualPitch, pitchResponse, pitchTrust,
                AttitudeGuidance.GlideScheduleLagSeconds, 0);
            double fallbackYaw = yaw.Update(error.Z, rate.Z, applied.Z, positive.Z, negative.Z,
                step, AttitudeGuidance.CoastMaxRate, 1, reset || manualYaw, yawResponse, yawTrust,
                AttitudeGuidance.GlideScheduleLagSeconds, 0);
            var proposal = new AttitudeVector(fallbackPitch, applied.Y, fallbackYaw);
            double pitchInput = response.Input(0, pitch.TargetRate, rate.X, applied.X, fallbackPitch,
                positive.X, negative.X, proposal, step, 1);
            double yawInput = response.Input(2, yaw.TargetRate, rate.Z, applied.Z, fallbackYaw,
                positive.Z, negative.Z, new AttitudeVector(pitchInput, applied.Y, fallbackYaw), step, 1);

            // Roll consumes only the authority left after following the target nose direction.
            RollBudget = Math.Max(0, 1 - Controller.Norm(pitchInput, yawInput));
            double fallbackRoll = roll.Update(error.Y, rate.Y, applied.Y, positive.Y, negative.Y,
                step, AttitudeGuidance.GlideRollRate, RollBudget, reset || manualRoll,
                rollResponse, rollTrust, AttitudeGuidance.RollScheduleLagSeconds, AttitudeGuidance.RollPositionGain);
            RollRequest = response.Input(1, roll.TargetRate, rate.Y, applied.Y, fallbackRoll,
                positive.Y, negative.Y, new AttitudeVector(pitchInput, applied.Y, yawInput), step, RollBudget);
            return new AttitudeVector(pitchInput, RollRequest, yawInput);
        }
    }
}
