layout(push_constant) uniform Step { uint phase; };
layout(set=0,binding=10,std430) buffer GroundTime {
    uint gxDispatch,gyDispatch,gzDispatch,peakBits;
    float secondsLeft,substep;
    uint steps,invalid;
};
// Each trial writes the opposite half of dyn_out. Accept by flipping
// parity only when all stages are safe across the entire watershed.
// Four layers of overlap give four nearest-neighbor updates per trial.
const int countSteps=4;
const int stride=16+2*countSteps;
const int size=stride*stride;
const int perLane=(size+255)/256;
shared uint peak;
shared uint s_anyMobile;
shared float s_elev[size];
shared float s_regolith[size];
shared float s_soilThick[size];
shared float s_standing[size];
shared float s_pond[size];
shared float s_mobile[2*size];

bool drained() { return (uint(melt_consts.w+0.5)&8u)!=0u; }

void advanceClock() {
    if(gl_LocalInvocationIndex!=0u)return;
    bool isDrained=drained();
    float interval=isDrained?dt_sec/float(countSteps):dt_sec;
    if(phase==0u) {
        uint n=uint(in_basin_tiles.length());
        gxDispatch=min(n,32768u);
        gyDispatch=(n+32767u)/32768u;
        gzDispatch=1u;
        peakBits=0u;
        secondsLeft=dt_sec;
        // Host seeds substep with the basin's previous seasonal substep hint
        // (or 0.0 on first step / live mode). Snap onto this interval's exact
        // binary32 dyadic grid so secondsLeft still lands on exact 0.0.
        float startStep=interval;
        if(isDrained && substep>0.0 && substep<interval) {
            for(int j=0;j<24 && startStep>substep;j++)startStep*=0.5;
        }
        substep=startStep;
        steps=0u;
        invalid=0u;
    } else if(secondsLeft>0.0) {
        // Half the inverse maximum Jacobian rate prevents a negative
        // amplification factor for the fastest linear diffusion mode.
        float demand=2.0*uintBitsToFloat(peakBits);
        if(isnan(demand) || isinf(demand))invalid=1u;
        if(substep*demand<=1.0) {
            // Live routing stops after one accepted Darcy step. The host
            // routes this duration before the next pressure evaluation.
            secondsLeft=isDrained?secondsLeft-float(countSteps)*substep:0.0;
            steps++;
        }
        if(invalid!=0u) { gxDispatch=0u; return; }
        if(secondsLeft==0.0) {
            if(isDrained) {
                // Publish the unconstrained dyadic stability estimate for the
                // next seasonal interval so tail clamping never shrinks the hint
                // and drying terrain grows back up immediately.
                float nextEst=interval;
                for(int j=0;j<24 && nextEst*demand>1.0;j++)nextEst*=0.5;
                if(nextEst*demand<=1.0)substep=nextEst;
            }
            gxDispatch=0u;
            return;
        }
        float estimate=interval;
        // A binary32 significand has 24 bits. Never keep subtracting
        // intervals too small to advance a clock on this dyadic grid.
        for(int j=0;j<24 && estimate*demand>1.0;j++)estimate*=0.5;
        if(estimate*demand>1.0) {
            invalid=1u;
            gxDispatch=0u;
            return;
        }
        substep=isDrained?min(estimate,secondsLeft/float(countSteps)):estimate;
        peakBits=0u;
    }
}
// x,y are soil and newly separated water. z,w retain their roundoff.
// The existing pond stays in dyn_in for live routing. Only drained
// initialization includes it in the total removed from the column.
vec4 stateAt(uint i) {
    if(steps==0u)return vec4(dyn_in[i].s0.y,drained()?dyn_in[i].s0.z:0.0,0.0,0.0);
    if((steps&1u)!=0u)return dyn_out[i].s0;
    return dyn_out[i].s1;
}
float mobileThickness(float soilW,float soilCap,float soilThick) {
    return min(soilThick,max(0.0,soilW-hydro_consts_1.y*soilCap)/(hydro_consts_1.x*(1.0-hydro_consts_1.y)));
}
// Mobile material continuing down a slope can transmit over the
// thickness present on BOTH sides. Only excess donor thickness opens
// onto air or standing water. Integrate pressure across that aperture.
// Return signed soil and surface contributions, plus the thickness
// controlling the current column's derivative. Apply K/dx² in the gather.
vec3 groundwaterFace(vec4 u,int here,int neighbor,int srcBase,bool isDrained) {
    float vb=s_mobile[srcBase+neighbor];
    if(vb<0.0 || (u.z==0.0 && vb==0.0))return vec3(0);
    float vx=s_elev[neighbor];
    float vy=s_regolith[neighbor];
    float vw=isDrained?0.0:s_pond[neighbor];
    precise float base=(u.x-vx)-(u.y-vy);
    precise float dh=(base+(u.z-vb))+(u.w-vw);
    bool donor=dh>=0.0;
    float aperture=donor?u.z+min(base,0.0):vb-max(base,0.0);
    if(aperture<=0.0)return vec3(0);
    int rec=donor?neighbor:here;
    float recThick=s_soilThick[rec];
    float contact=min(aperture,recThick);
    float transmitted=contact*abs(dh);
    float openHeight=aperture-contact;
    float discharge=0.0;
    if(openHeight>0.0) {
        float pond=donor?u.w:vw;
        float recStanding=isDrained?0.0:s_standing[rec];
        float top=(donor?base+u.z:vb-base)-recThick-recStanding;
        float air=clamp(top,0.0,openHeight);
        discharge=air*(pond+0.5*air)+(openHeight-air)*max(0.0,top+pond);
    }
    return donor ? vec3(-(transmitted+discharge),0.0,aperture+dh) : vec3(transmitted,discharge,aperture);
}
void addStore(inout float store,inout float remainder,float deltaDepth) {
    precise float increment=deltaDepth+remainder;
    precise float sum=store+increment;
    precise float changed=sum-store;
    precise float error=(store-(sum-changed))+(increment-changed);
    store=sum;
    remainder=error;
}
vec4 balance(vec4 v,float cap,float increment) {
    addStore(v.x,v.z,increment);
    if(v.x>cap || (v.x==cap && v.z>0.0)) {
        precise float excess=(v.x-cap)+v.z;
        addStore(v.y,v.w,excess);
        v.x=cap;
        v.z=0.0;
    }
    return v;
}
void groundwaterStep() {
    uint ti=gl_WorkGroupID.y*gl_NumWorkGroups.x+gl_WorkGroupID.x;
    if(ti>=uint(in_basin_tiles.length()))return;
    uint tile=in_basin_tiles[ti];
    bool isDrained=drained();
    int stages=isDrained?countSteps:1;
    int extent=16+2*stages;
    ivec2 origin=ivec2(tile&65535u,tile>>16u)*16-stages;
    int t=int(gl_LocalInvocationIndex);
    if(t==0) {
        peak=0u;
        s_anyMobile=0u;
    }
    barrier();
    vec4 water[perLane];
    float cap[perLane];
    uint cellIdx[perLane];
    bool anyMob=false;
    for(int j=0;j<perLane;j++) {
        cellIdx[j]=0xffffffffu;
        int k=t+256*j;
        if(k>=size || k%stride>=extent || k/stride>=extent)continue;
        ivec2 xy=origin+ivec2(k%stride,k/stride);
        bool inside=all(greaterThanEqual(xy,ivec2(0))) && all(lessThan(xy,ivec2(width,height)));
        uint i=inside?P(uint(xy.y)*width+uint(xy.x)):0xffffffffu;
        if(i==0xffffffffu || (terrainFlags(i)&0x01000000u)==0u) {
            s_mobile[k]=-1.0;
        } else {
            cellIdx[j]=i;
            float regolith=terrainSoil(i);
            float soilCap=hydro_consts_1.x*max(0.0,regolith+delta[i]);
            float soilThick=soilCap/hydro_consts_1.x;
            vec4 w=stateAt(i);
            float b=mobileThickness(w.x,soilCap,soilThick);
            cap[j]=soilCap;
            water[j]=w;
            s_elev[k]=terrainHeight(i);
            s_regolith[k]=regolith;
            s_soilThick[k]=soilThick;
            if(!isDrained) {
                float standing=dyn_in[i].s0.z;
                s_standing[k]=standing;
                s_pond[k]=w.x>=soilCap ? standing : 0.0;
            }
            s_mobile[k]=b;
            if(b>0.0 || w.x>soilCap || (w.x==soilCap && w.z>0.0))anyMob=true;
        }
    }
    if(anyMob)atomicOr(s_anyMobile,1u);
    barrier();
    if(s_anyMobile==0u) {
        // Zero mobile water and zero cap overflow anywhere in the 24x24
        // neighborhood: all Darcy fluxes and rates are identically 0.
        for(int j=0;j<perLane;j++) {
            uint i=cellIdx[j];
            if(i==0xffffffffu)continue;
            int k=t+256*j;
            ivec2 pos=ivec2(k%stride,k/stride);
            if(any(lessThan(pos,ivec2(stages))) || any(greaterThanEqual(pos,ivec2(16+stages))))continue;
            if(steps==0u) {
                // Seed both parity halves once on step 0 so subsequent
                // quiescent steps avoid dirtying dyn_out cache lines.
                dyn_out[i].s0=water[j];
                dyn_out[i].s1=water[j];
            } else if((steps&1u)==0u) {
                if(any(notEqual(floatBitsToUint(dyn_out[i].s0),floatBitsToUint(water[j]))))
                    dyn_out[i].s0=water[j];
            } else {
                if(any(notEqual(floatBitsToUint(dyn_out[i].s1),floatBitsToUint(water[j]))))
                    dyn_out[i].s1=water[j];
            }
        }
        return;
    }
    float fastest=0.0;
    float factor=hydro_consts_0.z/(dx*dx);
    float rateFactor=factor/(hydro_consts_1.x*(1.0-hydro_consts_1.y));
    for(int step=0;step<stages;step++) {
        if(step>0)barrier();
        int srcBase=(step&1)*size;
        int dstBase=((step+1)&1)*size;
        for(int j=0;j<perLane;j++) {
            int k=t+256*j;
            ivec2 pos=ivec2(k%stride,k/stride);
            if(any(lessThanEqual(pos,ivec2(step))) || any(greaterThanEqual(pos,ivec2(extent-1-step))))continue;
            float ub=s_mobile[srcBase+k];
            if(ub<0.0) {
                if(step+1<stages)s_mobile[dstBase+k]=ub;
                continue;
            }
            vec4 u=vec4(s_elev[k],s_regolith[k],ub,isDrained?0.0:s_pond[k]);
            precise vec3 x=groundwaterFace(u,k,k-1,srcBase,isDrained)+groundwaterFace(u,k,k+1,srcBase,isDrained);
            precise vec3 z=groundwaterFace(u,k,k-stride,srcBase,isDrained)+groundwaterFace(u,k,k+stride,srcBase,isDrained);
            precise vec3 rhs=x+z;
            float rate=rhs.z*rateFactor;
            fastest=max(fastest,rate);
            // The entire trial is rejected if this stage is inadmissible.
            if(2.0*rate*substep<=1.0) {
                water[j]=balance(water[j],cap[j],rhs.x*(factor*substep));
                addStore(water[j].y,water[j].w,rhs.y*(factor*substep));
            }
            if(step+1==stages) {
                uint i=cellIdx[j];
                if((steps&1u)==0u)dyn_out[i].s0=water[j];
                else dyn_out[i].s1=water[j];
            } else {
                s_mobile[dstBase+k]=mobileThickness(water[j].x,cap[j],s_soilThick[k]);
            }
        }
    }
    if(fastest!=0.0)atomicMax(peak,floatBitsToUint(fastest));
    barrier();
    if(t==0 && peak!=0u)atomicMax(peakBits,peak);
}
