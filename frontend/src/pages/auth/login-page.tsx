import '@/components/SkeletonLoader3D';
import React, { useState, useRef, useEffect } from 'react';
import { useNavigate, useParams, Link } from "react-router-dom";
import {
  Lock,
  Eye,
  EyeOff,
  User,
  Key,
  ShieldCheck,
  AlertCircle,
  ArrowLeft,
  CheckCircle2,
  Loader2,
} from "lucide-react";
import { AuthLayout, AuthRole } from '@/layouts/AuthLayout';
import apiClient from "@/lib/api-client";

type CardMotion = 'idle' | 'out-left' | 'in-right' | 'out-right' | 'in-left';

export const LoginPage: React.FC = () => {
  const navigate = useNavigate();
  const { role = "admin" } = useParams<{ role: string }>();
  const authRole = (role.toLowerCase() as AuthRole) || "admin";

  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [pin, setPin] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [step, setStep] = useState<1 | 2>(1);
  const [cardMotion, setCardMotion] = useState<CardMotion>('idle');
  const [loginVerified, setLoginVerified] = useState(false);

  const [error, setError] = useState("");
  const [lastError, setLastError] = useState("");
  const [isLoading, setIsLoading] = useState(false);
  const [loggedInUser, setLoggedInUser] = useState<any>(null);
  const [accessToken, setAccessToken] = useState<string>("");
  const [success, setSuccess] = useState(false);
  const [isExiting, setIsExiting] = useState(false);

  const pinInputRef = useRef<HTMLInputElement>(null);
  const timersRef = useRef<number[]>([]);

  const schedule = (fn: () => void, ms: number) => {
    const id = window.setTimeout(fn, ms);
    timersRef.current.push(id);
    return id;
  };

  useEffect(() => {
    return () => {
      timersRef.current.forEach((id) => window.clearTimeout(id));
    };
  }, []);

  const showError = (msg: string) => {
    setLastError(msg);
    setError(msg);
  };

  const clearError = () => {
    if (error) setError("");
  };

  const transitionToStep = (targetStep: 1 | 2) => {
    const goingToPin = targetStep === 2;
    setCardMotion(goingToPin ? 'out-left' : 'out-right');

    schedule(() => {
      setStep(targetStep);
      setCardMotion(goingToPin ? 'in-right' : 'in-left');

      // Double rAF guarantees browser paints the entry offset before gliding smoothly to idle
      window.requestAnimationFrame(() => {
        window.requestAnimationFrame(() => {
          setCardMotion('idle');
          if (goingToPin) {
            schedule(() => {
              pinInputRef.current?.focus({ preventScroll: true });
            }, 90);
          }
        });
      });
    }, 220);
  };

  const extractError = (err: any): string => {
    const data = err?.response?.data;
    if (!data) return err?.message || "Connection error. Please try again.";
    if (data.error?.message) return data.error.message;
    if (data.message) return data.message;
    return err?.response?.status === 401 ? "Invalid credentials." : "Login failed.";
  };

  const extractAuthData = (response: any) => {
    const root = response?.data || {};
    const inner = root.data || root;
    const token = inner.accessToken || inner.token || root.accessToken || root.token || "";
    const rawUser = inner.user || root.user || (inner.email ? inner : null);
    const instId = inner.institutionalId || root.institutionalId || rawUser?.institutionalId;
    const user = rawUser ? { ...rawUser, ...(instId ? { institutionalId: instId } : {}) } : null;
    return { token, user };
  };

  const getDashboard = (roleName: string): string => {
    const r = String(roleName || "").toLowerCase().trim();
    if (r === "admin" || r === "administrator" || r === "admin_technician" || r === "technician" || r === "lab_technician") return "/admin";
    if (r === "instructor" || r === "teacher") return "/instructor";
    if (r === "student" || r === "learner") return "/student";
    return "/admin";
  };

  const persistToken = (tok: string, usr: any) => {
    // Strictly tab-isolated sessionStorage ONLY ? never persist to localStorage
    localStorage.removeItem("labtrack_token");
    localStorage.removeItem("labtrack_user");
    if (tok) {
      sessionStorage.setItem("labtrack_token", tok);
    }
    if (usr) {
      sessionStorage.setItem("labtrack_user", JSON.stringify(usr));
    }
    sessionStorage.setItem("labtrack_pin_verified", "true");
    window.dispatchEvent(new Event("labtrack-auth-updated"));
  };

  const handleLoginSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (isLoading || loginVerified || cardMotion !== 'idle') return;
    clearError();
    setIsLoading(true);

    try {
      const response = await apiClient.post("/api/v1/auth/login", {
        usernameOrEmail: email.trim(),
        password,
        rememberMe: false,
        expectedRole: authRole.toUpperCase(),
      });
      const { token, user } = extractAuthData(response);
      if (!user) {
        showError("Invalid response from server.");
        setIsLoading(false);
        return;
      }

      // ROLE ISOLATION
      const userRole = String(user.role || '').toLowerCase().trim();
      const expectedRole = authRole.toLowerCase().trim();
      const isAdminRole = userRole === 'admin' || userRole === 'administrator' || userRole === 'admin_technician' || userRole === 'technician';
      const isInstructorRole = userRole === 'instructor' || userRole === 'teacher';
      const isStudentRole = userRole === 'student' || userRole === 'learner';
      let roleMatches = false;
      if (expectedRole === 'admin') roleMatches = isAdminRole;
      else if (expectedRole === 'instructor') roleMatches = isInstructorRole;
      else if (expectedRole === 'student') roleMatches = isStudentRole;
      else roleMatches = (userRole === expectedRole);

      if (!roleMatches) {
        const portalName =
          expectedRole === 'admin'
            ? 'Administrator'
            : expectedRole === 'instructor'
              ? 'Instructor'
              : expectedRole.charAt(0).toUpperCase() + expectedRole.slice(1);
        showError(`This account is not a ${portalName}. You cannot log in here.`);
        setIsLoading(false);
        return;
      }

      setLoggedInUser(user);
      setAccessToken(token || "");

      // Smooth 2-stage handoff: brief verified confirmation -> silky glide into Security PIN
      setIsLoading(false);
      setLoginVerified(true);
      setPin("");

      schedule(() => {
        transitionToStep(2);
        schedule(() => setLoginVerified(false), 260);
      }, 180);
    } catch (err: any) {
      showError(extractError(err));
      setIsLoading(false);
    }
  };

  const handlePinSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (isLoading || success || cardMotion !== 'idle') return;

    // STRICT: requires exactly 6 digits
    if (pin.length !== 6) {
      showError("PIN must be exactly 6 digits.");
      return;
    }

    clearError();
    setIsLoading(true);

    const go = (tok: string, usr: any) => {
      persistToken(tok, usr);
      setSuccess(true);
      setIsLoading(false);
      const path = getDashboard(usr?.role || "admin");

      // Crisp verified pulse -> seamless SPA portal entry
      schedule(() => setIsExiting(true), 160);
      schedule(() => {
        navigate(path, { replace: true });
        (window as any).__ltTriggerPortalSkeleton?.(850);
      }, 300);
    };

    try {
      const response = await apiClient.post("/api/v1/auth/verify-pin", {
        usernameOrEmail: (loggedInUser?.email || email).trim(),
        pin,
        expectedRole: authRole.toUpperCase(),
      });

      const { token, user } = extractAuthData(response);
      go(token || accessToken, user || loggedInUser);
    } catch (err: any) {
      const status = err?.response?.status;

      if (status === 403) {
        showError(extractError(err));
      } else if (status === 401 || status === 400) {
        showError("Invalid PIN. Please try again.");
        setPin("");
        window.requestAnimationFrame(() => {
          pinInputRef.current?.focus({ preventScroll: true });
        });
      } else {
        showError(extractError(err) || "PIN verification failed. Please try again.");
      }
      setIsLoading(false);
    }
  };

  const handleBackToLogin = () => {
    if (isLoading || success || cardMotion !== 'idle') return;
    clearError();
    setPin("");
    transitionToStep(1);
  };

  // Pure GPU transform + opacity transition classes for buttery Login <-> PIN glide
  const cardMotionClass =
    cardMotion === 'out-left'
      ? 'opacity-0 -translate-x-7 scale-[0.965] transition-[opacity,transform] duration-200 ease-in-out pointer-events-none'
      : cardMotion === 'in-right'
        ? 'opacity-0 translate-x-7 scale-[0.965] transition-none pointer-events-none'
        : cardMotion === 'out-right'
          ? 'opacity-0 translate-x-7 scale-[0.965] transition-[opacity,transform] duration-200 ease-in-out pointer-events-none'
          : cardMotion === 'in-left'
            ? 'opacity-0 -translate-x-7 scale-[0.965] transition-none pointer-events-none'
            : 'opacity-100 translate-x-0 scale-100 transition-[opacity,transform] duration-300 [transition-timing-function:cubic-bezier(0.22,1,0.36,1)]';

  return (
    <AuthLayout role={authRole}>
      <style>{`
        /* 100% GPU-Composited Animations ONLY (zero CPU repaint lag, zero conflict with error state) */
        @keyframes ltPageEnter {
          0% { opacity: 0; transform: translate3d(0, 12px, 0) scale(0.98); }
          100% { opacity: 1; transform: translate3d(0, 0, 0) scale(1); }
        }
        @keyframes popInGpu {
          0% { opacity: 0; transform: scale(0.6); }
          70% { opacity: 1; transform: scale(1.08); }
          100% { opacity: 1; transform: scale(1); }
        }
        @keyframes checkDraw {
          0% { stroke-dashoffset: 32; }
          100% { stroke-dashoffset: 0; }
        }
        @keyframes shockwaveGpu {
          0% { transform: scale(0.85); opacity: 0.7; }
          100% { transform: scale(1.85); opacity: 0; }
        }
        @keyframes shieldScanGpu {
          0% { transform: translate3d(0, -120%, 0); opacity: 0; }
          25%, 75% { opacity: 0.85; }
          100% { transform: translate3d(0, 220%, 0); opacity: 0; }
        }
        @keyframes floatBreatheGpu {
          0%, 100% { transform: translate3d(0, 0, 0); }
          50% { transform: translate3d(0, -4px, 0); }
        }
        @keyframes orbitGpu {
          0% { transform: rotate(0deg); }
          100% { transform: rotate(360deg); }
        }
        @keyframes auraOpacityGpu {
          0%, 100% { opacity: 0.45; }
          50% { opacity: 0.75; }
        }

        .lt-page-enter {
          animation: ltPageEnter 300ms cubic-bezier(0.22, 1, 0.36, 1) both;
          will-change: transform, opacity;
        }
        .animate-pop-gpu { animation: popInGpu 0.24s cubic-bezier(0.22, 1, 0.36, 1) both; }
        .animate-check-draw {
          stroke-dasharray: 32;
          stroke-dashoffset: 32;
          animation: checkDraw 0.26s cubic-bezier(0.22, 1, 0.36, 1) forwards;
        }
        .animate-shockwave-gpu { animation: shockwaveGpu 0.55s cubic-bezier(0.16, 1, 0.3, 1) forwards; }
        .animate-shield-scan {
          animation: shieldScanGpu 2.6s ease-in-out infinite;
          will-change: transform, opacity;
        }
        .animate-float-gpu {
          animation: floatBreatheGpu 2.6s ease-in-out infinite;
          will-change: transform;
        }
        .animate-orbit-gpu {
          animation: orbitGpu 0.85s linear infinite;
          will-change: transform;
        }
        .animate-aura-gpu {
          animation: auraOpacityGpu 3.8s ease-in-out infinite;
          will-change: opacity;
        }

        /* SECURE PIN INPUT — block copy/paste, no autofill */
        input.secure-pin {
          -webkit-text-security: disc !important;
          -moz-text-security: disc !important;
          text-security: disc !important;
          user-select: none;
        }
        input.secure-pin::-webkit-outer-spin-button,
        input.secure-pin::-webkit-inner-spin-button {
          -webkit-appearance: none;
          margin: 0;
        }
      `}</style>

      <div
        className={`w-full h-full flex flex-col items-center justify-center relative transition-[opacity,transform] duration-150 ease-out ${
          isExiting
            ? 'opacity-0 scale-[1.02] pointer-events-none'
            : 'lt-page-enter'
        }`}
      >
        <div className={`w-full max-w-md relative z-40 will-change-transform ${cardMotionClass}`}>
          {step === 1 ? (
            <div className="relative bg-white/95 backdrop-blur-md rounded-2xl sm:rounded-3xl shadow-2xl p-5 sm:p-8 w-full border border-white/60">
              <div className="text-center mb-6">
                <h2 className="text-xl sm:text-2xl font-black text-slate-900">Welcome!</h2>
                <p className="text-xs text-slate-500 mt-1">Sign in to your {authRole} account</p>
              </div>

              {/* Smooth Accordion Error Banner — zero sudden jolt /  */}
              <div
                className={`grid transition-[grid-template-rows,opacity,margin] duration-200 ease-out ${
                  error ? 'grid-rows-[1fr] opacity-100 mb-4' : 'grid-rows-[0fr] opacity-0 mb-0'
                }`}
              >
                <div className="overflow-hidden">
                  <div className="bg-rose-50 text-rose-600 p-2.5 rounded-xl text-[11px] font-bold text-center border border-rose-200 flex items-center justify-center gap-2">
                    <AlertCircle className="w-4 h-4 shrink-0" />
                    <span>{error || lastError}</span>
                  </div>
                </div>
              </div>

              <form onSubmit={handleLoginSubmit} className="space-y-4">
                <div>
                  <label className="block text-[10px] font-bold text-slate-700 uppercase mb-1">
                    {authRole === 'admin' ? 'Admin ID or Email' : 'Faculty ID or Email'}
                  </label>
                  <div className="relative group">
                    <User className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 group-focus-within:text-blue-500 transition-colors pointer-events-none" />
                    <input
                      type="text"
                      autoComplete="username"
                      value={email}
                      onChange={(e) => {
                        setEmail(e.target.value);
                        clearError();
                      }}
                      disabled={isLoading || loginVerified}
                      placeholder={authRole === 'admin' ? 'ADM-2026-001 or admin@labtrack.local' : 'FAC-2026-001 or name@jrmsu.edu.ph'}
                      className={`w-full bg-slate-50 border text-slate-900 placeholder-slate-400 pl-9 pr-3 py-2.5 rounded-xl text-xs outline-none focus:bg-white focus:ring-2 transition-colors duration-150 ${
                        error
                          ? 'border-rose-300 focus:border-rose-500 focus:ring-rose-500/15'
                          : 'border-slate-300 focus:border-blue-500 focus:ring-blue-500/20'
                      }`}
                      required
                    />
                  </div>
                </div>

                <div>
                  <label className="block text-[10px] font-bold text-slate-700 uppercase mb-1">Password</label>
                  <div className="relative group">
                    <Lock className="w-4 h-4 text-slate-400 absolute left-3 top-2.5 group-focus-within:text-blue-500 transition-colors pointer-events-none" />
                    <input
                      type={showPassword ? "text" : "password"}
                      autoComplete="current-password"
                      value={password}
                      onChange={(e) => {
                        setPassword(e.target.value);
                        clearError();
                      }}
                      disabled={isLoading || loginVerified}
                      placeholder="Password"
                      className={`w-full bg-slate-50 border text-slate-900 placeholder-slate-400 pl-9 pr-9 py-2.5 rounded-xl text-xs outline-none focus:bg-white focus:ring-2 transition-colors duration-150 ${
                        error
                          ? 'border-rose-300 focus:border-rose-500 focus:ring-rose-500/15'
                          : 'border-slate-300 focus:border-blue-500 focus:ring-blue-500/20'
                      }`}
                      required
                    />
                    <button
                      type="button"
                      onClick={() => setShowPassword(!showPassword)}
                      className="absolute right-2.5 top-2.5 text-slate-400 hover:text-slate-600 transition-colors"
                    >
                      {showPassword ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                    </button>
                  </div>
                  <div className="flex justify-end mt-1.5">
                    <Link to={`/forgot-password/${authRole}`} className="text-[10px] font-bold text-blue-600 hover:underline">
                      Forgot Password?
                    </Link>
                  </div>
                </div>

                <button
                  type="submit"
                  disabled={isLoading || loginVerified}
                  className={`w-full font-bold py-2.5 rounded-xl text-xs shadow-lg transition-[transform,background-color,opacity] duration-200 flex items-center justify-center gap-2 ${
                    loginVerified
                      ? 'bg-emerald-600 text-white shadow-emerald-500/30'
                      : 'bg-gradient-to-b from-blue-500 to-blue-600 hover:from-blue-500 hover:to-blue-700 text-white shadow-blue-600/30 hover:-translate-y-0.5 active:scale-[0.98] disabled:opacity-60'
                  }`}
                >
                  {loginVerified ? (
                    <>
                      <CheckCircle2 className="w-4 h-4 animate-pop-gpu" /> Verified — Opening PIN...
                    </>
                  ) : isLoading ? (
                    <>
                      <Loader2 className="w-4 h-4 animate-spin" /> Verifying...
                    </>
                  ) : (
                    "Next"
                  )}
                </button>
              </form>

              <div className="mt-5 text-center text-[11px] text-slate-500">
                No account?{' '}
                <Link to={`/register/${authRole}`} className="font-bold text-blue-600 hover:underline">
                  Create Account
                </Link>
              </div>
            </div>
          ) : (
            <div className="relative w-full">
              {/* Lightweight GPU Opacity-Only Backlight */}
              <div
                className={`absolute -inset-2 rounded-[30px] blur-xl pointer-events-none animate-aura-gpu ${
                  success
                    ? 'bg-gradient-to-br from-emerald-500/35 via-teal-400/25 to-emerald-500/35'
                    : 'bg-gradient-to-br from-blue-500/25 via-cyan-400/20 to-indigo-500/25'
                }`}
              />

              <div
                className={`relative rounded-3xl overflow-hidden backdrop-blur-md bg-gradient-to-br from-slate-900/95 via-slate-900/90 to-slate-950/98 border shadow-2xl transition-colors duration-200 ${
                  success
                    ? 'border-emerald-400/60 shadow-emerald-500/25'
                    : error
                      ? 'border-rose-400/45 shadow-black/60'
                      : 'border-white/15 shadow-black/60'
                }`}
              >
                {/* Top Laser Accent */}
                <div
                  className={`absolute top-0 left-1/2 -translate-x-1/2 w-56 h-[2px] rounded-full transition-colors duration-200 ${
                    success
                      ? 'bg-gradient-to-r from-transparent via-emerald-400 to-transparent'
                      : error
                        ? 'bg-gradient-to-r from-transparent via-rose-400 to-transparent'
                        : 'bg-gradient-to-r from-transparent via-cyan-400 to-transparent'
                  }`}
                />

                {/* HUD Corner Brackets */}
                <div
                  className={`absolute top-0 left-0 w-16 h-16 rounded-tl-3xl pointer-events-none border-t-2 border-l-2 transition-colors duration-200 ${
                    success ? 'border-emerald-400/60' : 'border-blue-400/40'
                  }`}
                />
                <div
                  className={`absolute top-0 right-0 w-16 h-16 rounded-tr-3xl pointer-events-none border-t-2 border-r-2 transition-colors duration-200 ${
                    success ? 'border-emerald-400/60' : 'border-blue-400/40'
                  }`}
                />
                <div
                  className={`absolute bottom-0 left-0 w-14 h-14 rounded-bl-3xl pointer-events-none border-b border-l transition-colors duration-200 ${
                    success ? 'border-teal-400/30' : 'border-cyan-400/20'
                  }`}
                />
                <div
                  className={`absolute bottom-0 right-0 w-14 h-14 rounded-br-3xl pointer-events-none border-b border-r transition-colors duration-200 ${
                    success ? 'border-teal-400/30' : 'border-cyan-400/20'
                  }`}
                />

                <div className="absolute inset-0 rounded-3xl pointer-events-none bg-[radial-gradient(ellipse_at_top_left,rgba(255,255,255,0.07),transparent_55%)]" />

                <div className="relative p-6 text-center z-10">
                  {/* Biometric Shield Badge */}
                  <div className="relative w-16 h-16 mx-auto mb-4 flex items-center justify-center">
                    {success && (
                      <span className="absolute inset-0 rounded-2xl border-2 border-emerald-400/80 animate-shockwave-gpu pointer-events-none" />
                    )}

                    {isLoading && !success && (
                      <span className="absolute -inset-1 rounded-[20px] border-2 border-transparent border-t-cyan-400 border-r-blue-500 animate-orbit-gpu pointer-events-none" />
                    )}

                    <div
                      className={`w-14 h-14 rounded-2xl flex items-center justify-center border shadow-lg transition-[transform,background-color,border-color] duration-200 relative overflow-hidden ${
                        success
                          ? 'bg-emerald-500/30 border-emerald-400/70 scale-105'
                          : 'bg-blue-600/20 border-blue-400/50 animate-float-gpu'
                      }`}
                    >
                      {!success && (
                        <span
                          aria-hidden="true"
                          className="absolute inset-x-0 h-4 bg-gradient-to-b from-transparent via-cyan-300/35 to-transparent animate-shield-scan pointer-events-none"
                        />
                      )}

                      {success ? (
                        <svg
                          className="w-7 h-7 text-emerald-300 animate-pop-gpu"
                          viewBox="0 0 24 24"
                          fill="none"
                          stroke="currentColor"
                          strokeWidth="2.8"
                          strokeLinecap="round"
                          strokeLinejoin="round"
                        >
                          <path d="M5 13l4 4L19 7" className="animate-check-draw" />
                        </svg>
                      ) : (
                        <ShieldCheck className="w-7 h-7 text-cyan-300 relative z-10" />
                      )}
                    </div>
                  </div>

                  <h2 className={`text-lg font-black mb-1 transition-colors duration-150 ${success ? 'text-emerald-300' : 'text-white'}`}>
                    {success ? "Verified!" : "Enter Security PIN"}
                  </h2>
                  <p className="text-[10px] text-slate-400 mb-5">
                    {success ? "Opening dashboard..." : `Security verification for ${loggedInUser?.email || email}`}
                  </p>

                  {/* Smooth Accordion Error Banner — zero sudden jolt / pitik */}
                  <div
                    className={`grid transition-[grid-template-rows,opacity,margin] duration-200 ease-out ${
                      error ? 'grid-rows-[1fr] opacity-100 mb-4' : 'grid-rows-[0fr] opacity-0 mb-0'
                    }`}
                  >
                    <div className="overflow-hidden">
                      <div className="bg-rose-500/20 text-rose-300 p-2 rounded-xl text-xs font-bold border border-rose-500/35 flex items-center justify-center gap-1.5">
                        <AlertCircle className="w-3.5 h-3.5 shrink-0" />
                        <span>{error || lastError}</span>
                      </div>
                    </div>
                  </div>

                  <form onSubmit={handlePinSubmit} className="space-y-5">
                    <div>
                      <div className="relative group">
                        <Key className="w-5 h-5 text-slate-500 absolute left-3.5 top-3 group-focus-within:text-cyan-400 transition-colors duration-150" />
                        <input
                          ref={pinInputRef}
                          type="password"
                          maxLength={6}
                          autoComplete="off"
                          inputMode="numeric"
                          pattern="[0-9]*"
                          value={pin}
                          onChange={(e) => {
                            const val = e.target.value.replace(/\D/g, '').slice(0, 6);
                            setPin(val);
                            clearError();
                          }}
                          onPaste={(e) => e.preventDefault()}
                          onCopy={(e) => e.preventDefault()}
                          onCut={(e) => e.preventDefault()}
                          disabled={isLoading || success}
                          className={`secure-pin w-full bg-slate-950/70 border text-white text-center text-xl tracking-[0.8em] font-sans rounded-2xl pl-10 pr-2 py-3 outline-none transition-colors duration-150 ${
                            success
                              ? 'border-emerald-400/70 bg-emerald-950/35'
                              : error
                                ? 'border-rose-400/70 bg-rose-950/20'
                                : pin.length === 6
                                  ? 'border-cyan-400/70 bg-blue-950/25'
                                  : 'border-slate-700 focus:border-cyan-400'
                          } disabled:opacity-60`}
                          placeholder="••••••"
                          required
                        />
                      </div>

                      {/* Zero-Lag 6-LED Tactile PIN Indicator */}
                      <div className="flex items-center justify-center gap-2 mt-3" aria-hidden="true">
                        {[0, 1, 2, 3, 4, 5].map((i) => {
                          const active = i < pin.length;
                          return (
                            <span
                              key={i}
                              className={`h-1.5 rounded-full transition-[width,background-color] duration-150 ${
                                success
                                  ? 'w-5 bg-emerald-400'
                                  : active
                                    ? 'w-5 bg-cyan-400'
                                    : 'w-2.5 bg-slate-700/80'
                              }`}
                            />
                          );
                        })}
                      </div>
                    </div>

                    <button
                      type="submit"
                      disabled={isLoading || success || pin.length !== 6}
                      className={`w-full font-black py-3 rounded-2xl text-sm tracking-wide transition-[transform,background-color,opacity] duration-150 flex items-center justify-center gap-2 ${
                        success
                          ? 'bg-emerald-600 text-white shadow-lg shadow-emerald-500/30 cursor-default'
                          : isLoading
                            ? 'bg-blue-500/80 text-white cursor-wait'
                            : pin.length === 6
                              ? 'bg-gradient-to-b from-blue-500 to-blue-600 hover:from-blue-400 hover:to-blue-600 text-white shadow-lg shadow-blue-600/35 hover:-translate-y-0.5 active:scale-[0.98]'
                              : 'bg-blue-600/35 text-slate-400 cursor-not-allowed'
                      }`}
                    >
                      {success ? (
                        <span className="animate-pop-gpu">Access Granted</span>
                      ) : isLoading ? (
                        <>
                          <Loader2 className="w-4 h-4 animate-spin" /> Checking...
                        </>
                      ) : (
                        "ENTER"
                      )}
                    </button>

                    <button
                      type="button"
                      onClick={handleBackToLogin}
                      disabled={isLoading || success}
                      className="inline-flex items-center justify-center gap-1 text-[10px] font-bold text-slate-400 hover:text-cyan-300 transition-colors duration-150 disabled:opacity-40"
                    >
                      <ArrowLeft className="w-3 h-3" />
                      Back to Login
                    </button>
                  </form>
                </div>
              </div>
            </div>
          )}
        </div>
      </div>
    </AuthLayout>
  );
};

export default LoginPage;