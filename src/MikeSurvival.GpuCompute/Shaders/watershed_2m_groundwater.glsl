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
shared vec4 heads[2*size];
shared vec2 surface[2*size];

bool drained() { return (uint(melt_consts.w+0.5)&8u)!=0u; }

void advanceClock() {
    if(gl_LocalInvocationIndex!=0u)return;
    float interval=drained()?dt_sec/float(countSteps):dt_sec;
    if(phase==0u) {
        uint n=uint(in_basin_tiles.length());
        gxDispatch=min(n,32768u);
        gyDispatch=(n+32767u)/32768u;
        gzDispatch=1u;
        peakBits=0u;
        secondsLeft=dt_sec;
        substep=interval;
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
            secondsLeft=drained()?secondsLeft-float(countSteps)*substep:0.0;
            steps++;
        }
        if(secondsLeft==0.0 || invalid!=0u) { gxDispatch=0u; return; }
        float estimate=interval;
        // A binary32 significand has 24 bits. Never keep subtracting
        // intervals too small to advance a clock on this dyadic grid.
        for(int j=0;j<24 && estimate*demand>1.0;j++)estimate*=0.5;
        if(estimate*demand>1.0) {
            invalid=1u;
            gxDispatch=0u;
            return;
        }
        substep=drained()?min(estimate,secondsLeft/float(countSteps)):estimate;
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
vec4 headAt(int k,vec4 v,float cap,vec2 bottom,float standing) {
    float b=min(cap/hydro_consts_1.x,max(0.0,v.x-hydro_consts_1.y*cap)/(hydro_consts_1.x*(1.0-hydro_consts_1.y)));
    float pond=v.x>=cap ? standing : 0.0;
    surface[k]=vec2(cap/hydro_consts_1.x,standing);
    return vec4(bottom,b,pond);
}
// Mobile material continuing down a slope can transmit over the
// thickness present on BOTH sides. Only excess donor thickness opens
// onto air or standing water. Integrate pressure across that aperture.
// Return signed soil and surface contributions, plus the thickness
// controlling the current column's derivative. Apply K/dx² in the gather.
vec3 groundwaterFace(vec4 u, int here, int lane) {
    vec4 v=heads[lane];
    if(v.z<0.0 || (u.z==0.0 && v.z==0.0))return vec3(0);
    precise float base=(u.x-v.x)-(u.y-v.y);
    precise float dh=(base+(u.z-v.z))+(u.w-v.w);
    bool donor=dh>=0.0;
    float aperture=donor?u.z+min(base,0.0):v.z-max(base,0.0);
    if(aperture<=0.0)return vec3(0);
    vec2 receiver=surface[donor?lane:here];
    float contact=min(aperture,receiver.x);
    float transmitted=contact*abs(dh);
    float openHeight=aperture-contact;
    float discharge=0.0;
    if(openHeight>0.0) {
        float pond=donor?u.w:v.w;
        float top=(donor?base+u.z:v.z-base)-receiver.x-receiver.y;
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
    int stages=drained()?countSteps:1;
    int extent=16+2*stages;
    ivec2 origin=ivec2(tile&65535u,tile>>16u)*16-stages;
    int t=int(gl_LocalInvocationIndex);
    if(t==0)peak=0u;
    vec4 water[perLane];
    float cap[perLane];
    for(int j=0;j<perLane;j++) {
        int k=t+256*j;
        if(k>=size || k%stride>=extent || k/stride>=extent)continue;
        ivec2 xy=origin+ivec2(k%stride,k/stride);
        bool inside=all(greaterThanEqual(xy,ivec2(0))) && all(lessThan(xy,ivec2(width,height)));
        uint i=inside?P(uint(xy.y)*width+uint(xy.x)):0xffffffffu;
        if(i==0xffffffffu || (terrainFlags(i)&0x01000000u)==0u) {
            heads[k]=vec4(0,0,-1,0);
        } else {
            cap[j]=hydro_consts_1.x*max(0.0,terrainSoil(i)+delta[i]);
            water[j]=stateAt(i);
            heads[k]=headAt(k,water[j],cap[j],vec2(terrainHeight(i),terrainSoil(i)),
                            drained()?0.0:dyn_in[i].s0.z);
        }
    }
    float fastest=0.0;
    float factor=hydro_consts_0.z/(dx*dx);
    float rateFactor=factor/(hydro_consts_1.x*(1.0-hydro_consts_1.y));
    for(int step=0;step<stages;step++) {
        barrier();
        int dst=((step+1)&1)*size;
        for(int j=0;j<perLane;j++) {
            int k=t+256*j;
            ivec2 pos=ivec2(k%stride,k/stride);
            if(any(lessThanEqual(pos,ivec2(step))) || any(greaterThanEqual(pos,ivec2(extent-1-step))))continue;
            int readPos=k+(step&1)*size;
            vec4 u=heads[readPos];
            if(u.z<0.0) {heads[k+dst]=u;continue;}
            precise vec3 x=groundwaterFace(u,readPos,readPos-1)+groundwaterFace(u,readPos,readPos+1);
            precise vec3 z=groundwaterFace(u,readPos,readPos-stride)+groundwaterFace(u,readPos,readPos+stride);
            precise vec3 rhs=x+z;
            float rate=rhs.z*rateFactor;
            fastest=max(fastest,rate);
            // The entire trial is rejected if this stage is inadmissible.
            if(2.0*rate*substep<=1.0) {
                water[j]=balance(water[j],cap[j],rhs.x*(factor*substep));
                addStore(water[j].y,water[j].w,rhs.y*(factor*substep));
            }
            if(step+1==stages) {
                ivec2 xy=origin+pos;
                uint i=P(uint(xy.y)*width+uint(xy.x));
                if((steps&1u)==0u)dyn_out[i].s0=water[j];
                else dyn_out[i].s1=water[j];
            } else heads[k+dst]=headAt(k+dst,water[j],cap[j],u.xy,0.0);
        }
    }
    atomicMax(peak,floatBitsToUint(fastest));
    barrier();
    if(t==0 && peak!=0u)atomicMax(peakBits,peak);
}
