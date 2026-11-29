import React, { useState } from 'react';
import { useNavigate, useParams, Link } from "react-router-dom";
import {
  Lock, Eye, EyeOff, Mail, MapPin, Key, AlertCircle, Sparkles,
  ShieldCheck, BadgeCheck, Search, CheckCircle2, Building2, Loader2, RefreshCw
} from "lucide-react";
import { AuthLayout, AuthRole } from '@/layouts/AuthLayout';
import apiClient from '@/lib/api-client';

interface VerifiedRosterProfile {
  institutionalId: string;
  firstName: string;
  lastName: string;
  fullName: string;
  email: string;
  department: string;
  userCategory: string;
  isClaimed: boolean;
}

export const RegisterPage: React.FC = () => {
  const navigate = useNavigate();
  const { role = "instructor" } = useParams<{ role: string }>();
  const authRole = (role.toLowerCase() as AuthRole) || "instructor";
  const isAdminPortal = authRole === "admin";
  const expectedCategory = isAdminPortal ? "ADMIN" : "INSTRUCTOR";
  const sampleId = isAdminPortal ? "ADM-2026-101" : "FAC-2026-101";

  const [institutionalId, setInstitutionalId] = useState("");
  const [verifiedProfile, setVerifiedProfile] = useState<VerifiedRosterProfile | null>(null);
  const [isVerifying, setIsVerifying] = useState(false);

  const [email, setEmail] = useState("");
  const campus = "Dapitan Main Campus";
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [pin, setPin] = useState("");

  const [showPassword, setShowPassword] = useState(false);
  const [showConfirmPassword, setShowConfirmPassword] = useState(false);

  const [error, setError] = useState("");
  const [isLoading, setIsLoading] = useState(false);
  const [isSuccess, setIsSuccess] = useState(false);

  const handleVerifyId = async () => {
    const cleanId = institutionalId.trim().toUpperCase();
    if (!cleanId) {
      setError(`Please enter your official ${isAdminPortal ? "Admin / Technician" : "Faculty / Employee"} ID Number (e.g., ${sampleId}).`);
      return;
    }

    setError("");
    setIsVerifying(true);
    setVerifiedProfile(null);

    try {
      const res = await apiClient.get(`/api/v1/auth/verify-id/${encodeURIComponent(cleanId)}`, {
        params: { category: expectedCategory },
      });
      const payload = res?.data?.data ?? res?.data ?? {};

      if (!payload.isValid) {
        setError(
          payload.message ||
            (isAdminPortal
              ? "Admin ID is not pre-authorized in the official Admin roster. Contact an existing System Administrator."
              : "Faculty ID not found in the official university roster.")
        );
        return;
      }

      if (payload.isClaimed) {
        setError(payload.message || `ID ${cleanId} is already activated. Please sign in instead.`);
        return;
      }

      const profile: VerifiedRosterProfile = {
        institutionalId: payload.institutionalId || cleanId,
        firstName: payload.firstName || "",
        lastName: payload.lastName || "",
        fullName: payload.fullName || `${payload.firstName || ""} ${payload.lastName || ""}`.trim(),
        email: payload.email || "",
        department: payload.department || (isAdminPortal ? "Laboratory Operations" : "College of Computing Studies"),
        userCategory: payload.userCategory || expectedCategory,
        isClaimed: !!payload.isClaimed,
      };
      setVerifiedProfile(profile);
      setInstitutionalId(profile.institutionalId);
      setEmail(profile.email);
    } catch (err: any) {
      const msg =
        err?.response?.data?.error?.message ||
        err?.response?.data?.message ||
        err?.message ||
        "Unable to verify ID. Please check your connection.";
      setError(msg);
    } finally {
      setIsVerifying(false);
    }
  };

  const handleRegister = async (e: React.FormEvent) => {
    e.preventDefault();
    setError("");

    if (!verifiedProfile) {
      return setError(`Please verify your official ${isAdminPortal ? "Admin" : "Faculty"} ID Number first.`);
    }
    if (!password || password.length < 6) {
      return setError("Please create a password (at least 6 characters).");
    }
    if (password !== confirmPassword) {
      return setError("Passwords do not match.");
    }
    if (pin.length !== 6) {
      return setError("Security PIN must be exactly 6 digits.");
    }

    setIsLoading(true);

    try {
      await apiClient.post("/api/v1/auth/register", {
        institutionalId: verifiedProfile.institutionalId,
        email: email.trim() || verifiedProfile.email,
        password,
        firstName: verifiedProfile.firstName,
        lastName: verifiedProfile.lastName,
        role: isAdminPortal ? "ADMIN_TECHNICIAN" : "INSTRUCTOR",
        pin,
        campus,
        schoolId: verifiedProfile.institutionalId,
      });
      setIsLoading(false);
      setIsSuccess(true);
      setTimeout(() => navigate(`/login/${authRole}`), 2600);
    } catch (err: any) {
      const msg =
        err?.response?.data?.error?.message ||
        err?.response?.data?.message ||
        err?.message ||
        "Account activation failed. Please try again.";
      setError(msg);
      setIsLoading(false);
    }
  };

  return (
    <AuthLayout role={authRole}>
      {/* SUCCESS MODAL */}
      {isSuccess && (
        <div className="fixed inset-0 z-[100] flex items-center justify-center bg-slate-950/90 backdrop-blur-xl p-4 animate-in fade-in duration-500">
          <div className="relative bg-slate-900 border border-slate-700/60 rounded-3xl p-8 sm:p-10 flex flex-col items-center text-center shadow-[0_20px_60px_rgba(0,0,0,0.6)] animate-in zoom-in-95 slide-in-from-bottom-4 duration-500 w-full max-w-md">
            <div className="relative w-20 h-20 sm:w-24 sm:h-24 mb-6">
              <div className="absolute inset-0 rounded-full border-2 border-emerald-500/25 animate-ping"></div>
              <div className="absolute inset-0 flex items-center justify-center bg-emerald-500/10 rounded-full">
                <svg className="w-12 h-12 sm:w-14 sm:h-14 text-emerald-400" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round">
                  <path d="M5 12l4 4L19 6" className="animate-draw" strokeDasharray="100" strokeDashoffset="100" />
                </svg>
              </div>
            </div>

            <h2 className="text-2xl sm:text-3xl font-black text-white mb-2 tracking-tight">
              Account Activated!
            </h2>
            <p className="text-sm text-slate-400 mb-7 leading-relaxed max-w-sm">
              Welcome, <strong className="text-white">{verifiedProfile?.fullName}</strong>.
              Sign in anytime using your ID (<span className="text-cyan-300 font-mono">{verifiedProfile?.institutionalId}</span>) or email and 6-digit PIN.
            </p>

            <div className="w-full bg-gradient-to-br from-slate-800/80 to-slate-900/80 border border-slate-700/80 rounded-2xl px-6 py-5 mb-7">
              <div className="flex items-center justify-center gap-1.5 mb-2">
                <Sparkles className="w-3 h-3 text-amber-400" />
                <span className="text-[10px] font-bold text-amber-300/90 uppercase tracking-[0.2em]">
                  {isAdminPortal ? "Verified Admin Authority Profile" : "Verified Institutional Profile"}
                </span>
                <Sparkles className="w-3 h-3 text-amber-400" />
              </div>
              <p className="text-xl sm:text-2xl font-black text-white tracking-tight leading-tight mb-2">
                {campus}
              </p>
              <div className="flex items-center justify-center gap-1.5">
                <MapPin className="w-3 h-3 text-emerald-400 shrink-0" />
                <span className="text-[11px] font-semibold text-emerald-300/90 tracking-wide">
                  {verifiedProfile?.department}
                </span>
              </div>
            </div>

            <div className="w-full space-y-2.5">
              <div className="w-full h-1 bg-slate-800 rounded-full overflow-hidden">
                <div className="h-full bg-emerald-500 animate-progress rounded-full"></div>
              </div>
              <p className="text-[10px] text-slate-500 uppercase tracking-widest font-semibold animate-pulse">
                Taking you to {isAdminPortal ? "Admin" : "Faculty"} Sign-In...
              </p>
            </div>

            <style>{`
              @keyframes dash { to { stroke-dashoffset: 0; } }
              .animate-draw { animation: dash 0.8s ease-in-out 0.2s forwards; }
              @keyframes progress { 0% { width: 0%; } 100% { width: 100%; } }
              .animate-progress { animation: progress 2.6s linear forwards; }
            `}</style>
          </div>
        </div>
      )}

      {/* MAIN ACTIVATION CARD (SAME STRUCTURE FOR BOTH ADMIN & INSTRUCTOR) */}
      <div className="w-full h-full flex flex-col items-center justify-center animate-in fade-in zoom-in-[0.97] slide-in-from-bottom-12 duration-700 ease-out fill-mode-both relative">
        <div className="relative z-40 bg-white/95 backdrop-blur-2xl rounded-2xl sm:rounded-3xl shadow-2xl p-5 sm:p-8 w-full max-w-lg border border-white/50">
          <div className="text-center mb-4 sm:mb-5">
            <span className={`inline-flex items-center gap-1.5 px-3 py-1 rounded-full text-[10px] font-extrabold uppercase tracking-wider mb-2 border ${
              isAdminPortal
                ? "bg-indigo-50 border-indigo-200 text-indigo-700"
                : "bg-blue-50 border-blue-200 text-blue-700"
            }`}>
              {isAdminPortal ? <ShieldCheck className="w-3.5 h-3.5" /> : <BadgeCheck className="w-3.5 h-3.5" />}
              {isAdminPortal ? "Pre-Authorized Admin / Tech Activation" : "Official University Roster Activation"}
            </span>
            <h2 className="text-xl sm:text-2xl font-black text-slate-900">
              {isAdminPortal ? "Activate Admin Account" : "Activate Instructor Account"}
            </h2>
            <p className="text-xs text-slate-500 mt-1">
              {isAdminPortal
                ? "Verify your pre-authorized Admin / Technician ID Number to set your password and 6-digit PIN"
                : "Verify your official Faculty ID Number to set your password and 6-digit PIN"}
            </p>
          </div>

          {error && (
            <div className="mb-3 bg-rose-50 text-rose-600 p-2.5 rounded-xl text-xs font-bold text-center border border-rose-200 flex items-center justify-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0" /><span>{error}</span>
            </div>
          )}

          {/* STEP 1: OFFICIAL ROSTER ID VERIFICATION */}
          <div className="mb-4">
            <label className="block text-[10px] sm:text-xs font-bold text-slate-700 uppercase mb-1">
              {isAdminPortal ? "Authorized Admin / Technician ID Number" : "Official Faculty / Employee ID Number"}
            </label>
            <div className="flex gap-2">
              <div className="relative flex-1">
                <Search className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 pointer-events-none" />
                <input
                  type="text"
                  value={institutionalId}
                  onChange={(e) => {
                    setInstitutionalId(e.target.value.toUpperCase());
                    if (verifiedProfile) setVerifiedProfile(null);
                    setError("");
                  }}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" && !verifiedProfile) {
                      e.preventDefault();
                      handleVerifyId();
                    }
                  }}
                  placeholder={`e.g., ${sampleId}`}
                  disabled={isVerifying || isLoading}
                  className="w-full bg-slate-50 border border-slate-300 text-slate-900 placeholder-slate-400 text-xs sm:text-sm rounded-xl pl-9 pr-3 py-2 outline-none focus:border-blue-500 focus:bg-white font-mono font-bold tracking-wide uppercase"
                />
              </div>
              <button
                type="button"
                onClick={handleVerifyId}
                disabled={isVerifying || isLoading || !institutionalId.trim()}
                className="px-4 py-2 rounded-xl bg-slate-900 hover:bg-blue-600 text-white text-xs font-bold transition-all disabled:opacity-50 flex items-center gap-1.5 shrink-0 shadow-md"
              >
                {isVerifying ? (
                  <><Loader2 className="w-3.5 h-3.5 animate-spin" /> Checking...</>
                ) : verifiedProfile ? (
                  <><RefreshCw className="w-3.5 h-3.5" /> Re-Verify</>
                ) : (
                  "Verify ID"
                )}
              </button>
            </div>
          </div>

          {/* VERIFIED ROSTER PROFILE PREVIEW */}
          {verifiedProfile && (
            <div className="mb-4 p-3.5 rounded-2xl bg-emerald-50/90 border border-emerald-200 text-left animate-in fade-in slide-in-from-top-2 duration-300">
              <div className="flex items-center justify-between gap-2 mb-1.5">
                <span className="inline-flex items-center gap-1.5 text-[11px] font-black text-emerald-800 uppercase tracking-wide">
                  <CheckCircle2 className="w-4 h-4 text-emerald-600" />
                  {isAdminPortal ? "Admin Authority Verified" : "Roster Identity Verified"}
                </span>
                <span className="px-2 py-0.5 rounded-md bg-emerald-600 text-white font-mono text-[10px] font-bold">
                  {verifiedProfile.institutionalId}
                </span>
              </div>
              <p className="text-sm font-black text-slate-900">{verifiedProfile.fullName}</p>
              <div className="flex flex-wrap items-center gap-x-3 gap-y-1 mt-1 text-[11px] text-slate-600">
                <span className="inline-flex items-center gap-1">
                  <Building2 className="w-3.5 h-3.5 text-emerald-600" /> {verifiedProfile.department}
                </span>
                <span className="inline-flex items-center gap-1">
                  <Mail className="w-3.5 h-3.5 text-emerald-600" /> {verifiedProfile.email}
                </span>
              </div>
            </div>
          )}

          {/* STEP 2: CREDENTIAL SETUP FORM (UNLOCKS ONCE OFFICIAL ID IS VERIFIED) */}
          <form onSubmit={handleRegister} className={`space-y-3 transition-opacity duration-200 ${verifiedProfile ? 'opacity-100' : 'opacity-45 pointer-events-none select-none'}`}>
            <div>
              <label className="block text-[10px] sm:text-xs font-bold text-slate-700 uppercase mb-1">
                Institutional Email (Editable)
              </label>
              <div className="relative">
                <Mail className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 pointer-events-none" />
                <input
                  type="email"
                  value={email}
                  onChange={(e) => setEmail(e.target.value)}
                  placeholder={isAdminPortal ? "admin@jrmsu.edu.ph" : "faculty@jrmsu.edu.ph"}
                  className="w-full bg-slate-50 border border-slate-300 text-slate-900 placeholder-slate-400 text-xs sm:text-sm rounded-xl pl-9 pr-3 py-2 outline-none focus:border-blue-500 transition-all font-medium"
                  required
                />
              </div>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
              <div>
                <label className="block text-[10px] sm:text-xs font-bold text-slate-700 uppercase mb-1">Password</label>
                <div className="relative">
                  <Lock className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 pointer-events-none" />
                  <input
                    type={showPassword ? "text" : "password"}
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    placeholder="Create password"
                    className="w-full bg-slate-50 border border-slate-300 text-slate-900 placeholder-slate-400 text-xs sm:text-sm rounded-xl pl-9 pr-9 py-2 outline-none focus:border-blue-500 transition-all font-medium"
                    required
                  />
                  <button type="button" onClick={() => setShowPassword(!showPassword)} className="absolute right-2.5 top-2.5 text-slate-400 hover:text-slate-600">
                    {showPassword ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                  </button>
                </div>
              </div>
              <div>
                <label className="block text-[10px] sm:text-xs font-bold text-slate-700 uppercase mb-1">Confirm Password</label>
                <div className="relative">
                  <Lock className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 pointer-events-none" />
                  <input
                    type={showConfirmPassword ? "text" : "password"}
                    value={confirmPassword}
                    onChange={(e) => setConfirmPassword(e.target.value)}
                    placeholder="Re-type password"
                    className="w-full bg-slate-50 border border-slate-300 text-slate-900 placeholder-slate-400 text-xs sm:text-sm rounded-xl pl-9 pr-9 py-2 outline-none focus:border-blue-500 transition-all font-medium"
                    required
                  />
                  <button type="button" onClick={() => setShowConfirmPassword(!showConfirmPassword)} className="absolute right-2.5 top-2.5 text-slate-400 hover:text-slate-600">
                    {showConfirmPassword ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                  </button>
                </div>
              </div>
            </div>

            <div>
              <label className="block text-[10px] sm:text-xs font-bold text-slate-700 uppercase mb-1">
                {isAdminPortal ? "6-Digit Admin Authority PIN" : "6-Digit Security PIN"}
              </label>
              <div className="relative">
                <Key className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 pointer-events-none" />
                <input
                  type="password"
                  maxLength={6}
                  inputMode="numeric"
                  pattern="[0-9]*"
                  value={pin}
                  onChange={(e) => setPin(e.target.value.replace(/\D/g, ''))}
                  placeholder="??????"
                  className="w-full bg-slate-50 border border-slate-300 text-slate-900 placeholder-slate-400 text-xs sm:text-sm rounded-xl pl-9 pr-3 py-2 outline-none focus:border-blue-500 font-sans tracking-widest transition-all"
                  required
                  minLength={6}
                />
              </div>
              <p className="text-[10px] text-slate-500 mt-1">
                Required for 2-stage security verification during {isAdminPortal ? "Admin" : "Faculty"} sign-in.
              </p>
            </div>

            <button
              type="submit"
              disabled={isLoading || !verifiedProfile}
              className="w-full bg-blue-600 hover:bg-blue-700 text-white font-bold py-2.5 sm:py-3 rounded-xl shadow-lg transition-all duration-300 hover:-translate-y-0.5 active:scale-95 text-xs sm:text-sm disabled:opacity-60 mt-1"
            >
              {isLoading ? "Activating Account..." : isAdminPortal ? "Activate Admin Account" : "Activate Instructor Account"}
            </button>
          </form>

          <div className="mt-4 pt-3.5 border-t border-slate-200 text-center space-y-1.5">
            <p className="text-xs text-slate-500">
              Already have an account? <Link to={`/login/${authRole}`} className="font-bold text-blue-600 hover:underline">Sign in</Link>
            </p>
            <p className="text-[10px] text-slate-400">
              {isAdminPortal
                ? "Only Admin / Technician IDs pre-authorized by an existing System Administrator can activate an account."
                : "Students do not need an account ? scan any workstation QR code directly."}
            </p>
          </div>
        </div>
      </div>
    </AuthLayout>
  );
};

export default RegisterPage;
